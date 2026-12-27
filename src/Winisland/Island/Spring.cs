using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Media;

namespace Winisland.Island;

/// <summary>SwiftUI's spring parameters: response is the undamped period in seconds.</summary>
internal readonly record struct SpringSpec(double Response, double Damping);

/// <summary>
/// A damped oscillator solved in closed form. Retargeting keeps the presented
/// value and its velocity, so an interrupted movement never jumps.
/// </summary>
internal sealed class Spring
{
    private double _offset, _velocity, _startedAt, _easeFrom;
    private bool _easing;
    private SpringSpec _spec = new(0.3, 1);
    public double Target { get; private set; }

    public Spring(double value) => Target = value;

    public void Snap(double value) { Target = value; _offset = _velocity = 0; _easing = false; }

    public void To(double target, SpringSpec spec, double now, bool reduceMotion = false)
    {
        var (value, velocity) = Sample(now);
        Target = target;
        _spec = spec;
        _startedAt = now;
        _easing = reduceMotion;
        _easeFrom = value;
        _offset = value - target;
        _velocity = reduceMotion ? 0 : velocity;
    }

    public double Value(double now) => Sample(now).Value;
    public double Velocity(double now) => Sample(now).Velocity;

    public (double Value, double Velocity) Sample(double now)
    {
        var t = Math.Max(0, now - _startedAt);
        if (_easing)
        {
            var p = Math.Min(1, t / Motion.ReducedSeconds);
            var eased = p < 0.5 ? 2 * p * p : 1 - 2 * (1 - p) * (1 - p);
            return (_easeFrom + (Target - _easeFrom) * eased, 0);
        }
        if (_offset == 0 && _velocity == 0) return (Target, 0);
        var w = 2 * Math.PI / _spec.Response;
        var z = _spec.Damping;
        if (z >= 0.9999)
        {
            var decay = Math.Exp(-w * t);
            var slope = _velocity + w * _offset;
            return (Target + (_offset + slope * t) * decay, (_velocity - w * slope * t) * decay);
        }
        var wd = w * Math.Sqrt(1 - z * z);
        var envelope = Math.Exp(-z * w * t);
        var b = (_velocity + z * w * _offset) / wd;
        var (sin, cos) = Math.SinCos(wd * t);
        var x = envelope * (_offset * cos + b * sin);
        return (Target + x, envelope * ((b * wd - z * w * _offset) * cos - (_offset * wd + z * w * b) * sin));
    }

    public bool Settled(double now, double tolerance = 0.01)
    {
        if (_easing) return now - _startedAt >= Motion.ReducedSeconds;
        var (value, velocity) = Sample(now);
        return Math.Abs(value - Target) < tolerance && Math.Abs(velocity) < tolerance * 20;
    }
}

/// <summary>Calls back once per display frame, and only while something is moving.</summary>
internal static class FrameClock
{
    private static readonly List<Func<double, bool>> Movers = new();
    private static bool _running;
    public static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    public static bool Running => _running;
    internal static long Frames { get; private set; }
    internal static double WorstGap { get; set; }
    private static double _last;

    /// <summary>The callback returns false once it has come to rest.</summary>
    public static void Run(Func<double, bool> mover)
    {
        if (!Movers.Contains(mover)) Movers.Add(mover);
        if (_running) return;
        _running = true;
        _last = 0;
        CompositionTarget.Rendering += OnRendering;
    }

    private static void OnRendering(object? sender, EventArgs args)
    {
        var now = Now;
        if (_last > 0) WorstGap = Math.Max(WorstGap, now - _last);
        _last = now;
        Frames++;
        for (var i = Movers.Count - 1; i >= 0; i--)
            if (i < Movers.Count && !Movers[i](now)) Movers.RemoveAt(i);
        if (Movers.Count > 0) return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
    }
}

/// <summary>One springy number that reports each frame while it moves.</summary>
internal sealed class SpringValue
{
    private readonly Spring _spring;
    private readonly Action<double> _changed;
    private readonly double _tolerance;
    private readonly Func<double, bool> _tick;

    public SpringValue(double value, Action<double> changed, double tolerance = 0.002)
    {
        _spring = new Spring(value); _changed = changed; _tolerance = tolerance; _tick = Tick;
    }
    public double Target => _spring.Target;
    public double Current => _spring.Value(FrameClock.Now);
    public void Snap(double value) { _spring.Snap(value); _changed(value); }
    public void To(double target, SpringSpec spec)
    {
        if (_spring.Target == target) return;
        _spring.To(target, spec, FrameClock.Now, Motion.Reduced);
        FrameClock.Run(_tick);
    }
    private bool Tick(double now)
    {
        if (_spring.Settled(now, _tolerance)) { _spring.Snap(_spring.Target); _changed(_spring.Target); return false; }
        _changed(_spring.Value(now));
        return true;
    }
}
