using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.Effects;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>
/// Records a screen, or part of one, to an MP4 with what Windows already has: its
/// capture API, the graphics card's encoder and WASAPI for sound. Frames never
/// leave the graphics card.
/// </summary>
internal sealed class ScreenRecorder
{
    private sealed class Held
    {
        private int _users = 1; private readonly Direct3D11CaptureFrame _frame;
        public Held(Direct3D11CaptureFrame frame) => _frame = frame;
        public IDirect3DSurface Surface => _frame.Surface;
        public Held Take() { Interlocked.Increment(ref _users); return this; }
        public void Drop() { if (Interlocked.Decrement(ref _users) == 0) _frame.Dispose(); }
    }

    private const int Chunk = 960; // 20 ms of sound
    private readonly object _gate = new();
    private readonly Stopwatch _clock = new();
    private readonly ManualResetEventSlim _first = new(false);
    private readonly List<(IWaveIn Capture, BufferedWaveProvider Buffer)> _inputs = new();
    private MixingSampleProvider? _mix;
    private Held? _latest;
    private volatile bool _stopping;
    private long _pictures, _sounds;
    private int _fps;
    private Task? _work;
    public TimeSpan Elapsed => _clock.Elapsed;
    public string Path { get; private set; } = "";

    /// <param name="area">Inside the monitor, in real pixels. Null records all of it.</param>
    public async Task Start(IntPtr monitor, Int32Rect? area, bool sound, bool mic, int fps, string path)
    {
        Path = path; _fps = fps;
        var device = MakeDevice(); var item = ItemFor(monitor); var size = item.Size;
        var cut = area ?? new Int32Rect(0, 0, size.Width, size.Height);
        // The encoder only takes even sizes.
        int width = Math.Max(32, cut.Width & ~1), height = Math.Max(32, cut.Height & ~1);
        cut = new Int32Rect(Math.Clamp(cut.X, 0, Math.Max(0, size.Width - width)), Math.Clamp(cut.Y, 0, Math.Max(0, size.Height - height)), width, height);

        var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 6, size);
        var session = pool.CreateCaptureSession(item); HideBorder(session);
        pool.FrameArrived += (sender, _) =>
        {
            if (_stopping) return;
            var frame = sender.TryGetNextFrame(); if (frame is null) return;
            Held? old; lock (_gate) { old = _latest; _latest = new Held(frame); }
            old?.Drop(); _first.Set();
        };

        var picture = new VideoStreamDescriptor(VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)size.Width, (uint)size.Height));
        picture.EncodingProperties.FrameRate.Numerator = (uint)fps; picture.EncodingProperties.FrameRate.Denominator = 1;
        if (sound || mic) OpenSound(sound, mic);
        var source = _mix is null ? new MediaStreamSource(picture) : new MediaStreamSource(picture, new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(48000, 2, 16)));
        source.BufferTime = TimeSpan.Zero;
        source.Starting += (_, args) => args.Request.SetActualStartPosition(TimeSpan.Zero);
        source.SampleRequested += (_, args) =>
        {
            var deferral = args.Request.GetDeferral();
            Task.Run(() =>
            {
                try { args.Request.Sample = args.Request.StreamDescriptor is VideoStreamDescriptor ? NextPicture() : NextSound(); }
                catch (Exception ex) { Log.Error("Record a sample", ex); _stopping = true; }
                finally { deferral.Complete(); }
            });
        };

        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        profile.Video.Width = (uint)width; profile.Video.Height = (uint)height; profile.Video.FrameRate.Numerator = (uint)fps; profile.Video.FrameRate.Denominator = 1;
        // Enough for small text to stay sharp, scaled to the size of the picture.
        profile.Video.Bitrate = (uint)Math.Clamp((long)width * height * fps / 9, 1_500_000, 40_000_000);
        if (_mix is null) profile.Audio = null;

        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
        if (width != size.Width || height != size.Height)
        {
            var crop = new VideoTransformEffectDefinition { CropRectangle = new Windows.Foundation.Rect(cut.X, cut.Y, width, height), OutputSize = new Windows.Foundation.Size(width, height) };
            transcoder.AddVideoEffect(crop.ActivatableClassId, true, crop.Properties);
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var file = File.Open(path, FileMode.Create, FileAccess.ReadWrite); var output = file.AsRandomAccessStream();
        void Close()
        {
            _stopping = true; _clock.Stop(); session.Dispose(); pool.Dispose();
            lock (_gate) { _latest?.Drop(); _latest = null; }
            foreach (var (capture, _) in _inputs) { try { capture.StopRecording(); } catch (COMException) { } capture.Dispose(); }
            _inputs.Clear(); output.Dispose(); file.Dispose(); (device as IDisposable)?.Dispose();
        }
        try
        {
            session.StartCapture();
            if (!await Task.Run(() => _first.Wait(4000))) throw new InvalidOperationException("La pantalla no envía imágenes");
            var ready = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, output, profile);
            if (!ready.CanTranscode) throw new InvalidOperationException("Windows no puede codificarlo: " + ready.FailureReason);
            foreach (var (capture, _) in _inputs) capture.StartRecording();
            _clock.Start();
            _work = Task.Run(async () => { try { await ready.TranscodeAsync(); } finally { Close(); } });
        }
        catch { Close(); try { File.Delete(path); } catch (IOException) { } throw; }
    }

    public async Task Stop() { _stopping = true; if (_work is not null) await _work; }

    // A steady rate: when nothing moves on screen Windows sends no frames, so the last one goes again.
    private MediaStreamSample? NextPicture()
    {
        var at = TimeSpan.FromSeconds((double)_pictures / _fps); var wait = at - _clock.Elapsed;
        if (wait > TimeSpan.Zero) Thread.Sleep(wait);
        // Fallen behind: skip ahead instead of piling up.
        else if (wait < TimeSpan.FromMilliseconds(-250)) { _pictures = (long)(_clock.Elapsed.TotalSeconds * _fps); at = TimeSpan.FromSeconds((double)_pictures / _fps); }
        Held held; lock (_gate) { if (_stopping || _latest is null) return null; held = _latest.Take(); }
        _pictures++;
        var sample = MediaStreamSample.CreateFromDirect3D11Surface(held.Surface, at); sample.Duration = TimeSpan.FromSeconds(1.0 / _fps);
        sample.Processed += (_, _) => held.Drop(); return sample;
    }

    private MediaStreamSample? NextSound()
    {
        var at = TimeSpan.FromSeconds(_sounds * (double)Chunk / 48000); var wait = at + TimeSpan.FromMilliseconds(120) - _clock.Elapsed;
        if (wait > TimeSpan.Zero) Thread.Sleep(wait);
        if (_stopping) return null;
        foreach (var (_, buffer) in _inputs)
        {
            // Two clocks drift apart: drop the excess before anyone hears it as delay.
            if (buffer.BufferedDuration < TimeSpan.FromMilliseconds(400)) continue;
            var block = buffer.WaveFormat.BlockAlign; var spare = (buffer.BufferedBytes - buffer.WaveFormat.AverageBytesPerSecond / 10) / block * block;
            if (spare > 0) buffer.Read(new byte[spare], 0, spare);
        }
        var floats = new float[Chunk * 2]; _mix!.Read(floats, 0, floats.Length);
        var bytes = new byte[floats.Length * 2];
        for (var i = 0; i < floats.Length; i++) { var value = (short)Math.Clamp(floats[i] * 32767, -32768, 32767); bytes[i * 2] = (byte)value; bytes[i * 2 + 1] = (byte)(value >> 8); }
        _sounds++;
        var sample = MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(), at); sample.Duration = TimeSpan.FromMilliseconds(20); return sample;
    }

    private void OpenSound(bool sound, bool mic)
    {
        void Add(Func<WasapiCapture> open)
        {
            try
            {
                var capture = open(); var buffer = new BufferedWaveProvider(capture.WaveFormat) { ReadFully = true, DiscardOnBufferOverflow = true, BufferDuration = TimeSpan.FromSeconds(3) };
                capture.DataAvailable += (_, args) => buffer.AddSamples(args.Buffer, 0, args.BytesRecorded);
                ISampleProvider samples = buffer.ToSampleProvider();
                if (samples.WaveFormat.Channels == 1) samples = new MonoToStereoSampleProvider(samples);
                else if (samples.WaveFormat.Channels > 2) samples = new MultiplexingSampleProvider(new[] { samples }, 2);
                if (samples.WaveFormat.SampleRate != 48000) samples = new WdlResamplingSampleProvider(samples, 48000);
                _mix ??= new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)) { ReadFully = true };
                _mix.AddMixerInput(samples); _inputs.Add((capture, buffer));
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { Log.Error("Open sound for the recording", ex); }
        }
        if (sound) Add(() => new WasapiLoopbackCapture());
        if (mic) Add(() => new WasapiCapture());
    }

    // The few places where these APIs still need plain COM.

    private static IDirect3DDevice MakeDevice()
    {
        // 0x20: BGRA. Hardware first, then the software device.
        if (D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out var device, out _, out var context) < 0)
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out device, out _, out context));
        Marshal.Release(context); var id = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, ref id, out var dxgi)); Marshal.Release(device);
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var wrapped)); Marshal.Release(dxgi);
        try { return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(wrapped); } finally { Marshal.Release(wrapped); }
    }

    private static GraphicsCaptureItem ItemFor(IntPtr monitor)
    {
        const string name = "Windows.Graphics.Capture.GraphicsCaptureItem"; var interop = typeof(ICaptureItemInterop).GUID; var item = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        Marshal.ThrowExceptionForHR(WindowsCreateString(name, name.Length, out var text));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(text, ref interop, out var factory));
            var made = factory.CreateForMonitor(monitor, ref item);
            try { return GraphicsCaptureItem.FromAbi(made); } finally { Marshal.Release(made); }
        }
        finally { WindowsDeleteString(text); }
    }

    // Windows 11 draws a yellow frame round what is being recorded unless asked not to.
    private static void HideBorder(GraphicsCaptureSession session)
    {
        var id = new Guid("F2CDD966-22AE-5EA1-9596-3A289344C3BE");
        if (Marshal.QueryInterface(((WinRT.IWinRTObject)session).NativeObject.ThisPtr, ref id, out var three) < 0) return;
        try { Marshal.GetDelegateForFunctionPointer<PutBool>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(three), 7 * IntPtr.Size))(three, 0); } finally { Marshal.Release(three); }
    }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int PutBool(IntPtr self, byte value);

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureItemInterop { IntPtr CreateForWindow(IntPtr window, ref Guid id); IntPtr CreateForMonitor(IntPtr monitor, ref Guid id); }
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr name, ref Guid id, out ICaptureItemInterop factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string text, int length, out IntPtr result);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr text);
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, IntPtr levels, uint count, uint version, out IntPtr device, out int level, out IntPtr context);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);
}
