using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using static System.Math;
using V = System.Windows.Point;

namespace Winisland.Island;

// Translated from Veylit's PetArt.swift (MIT, Veylit contributors).
//
// Every pet is a small skeleton posed by a handful of numbers. Behaviour only changes
// those numbers, so any two poses blend into each other. The pet faces right, stands
// on y = 0, and y goes up.

internal enum PetKind { Cat, Dog, Wolf, Parrot, Bunny, Penguin }

[StructLayout(LayoutKind.Sequential)]
internal struct PetPose
{
    /// How far through a stride. Never blended, so it stays first.
    public double Phase;
    // These settle, the way limbs do.
    public double Step, Bound, Sit, Lie, Curl, Bow, Look, Drop, Reach, Tail, Paw, Ears, Wing, Slide, Tongue;
    // These snap.
    public double Lift, Pitch, Roll, Squash, Shut, Mouth, Wag, Flap;
    private const int Slow = 15, All = 24;
    private static Span<double> Numbers(ref PetPose pose) => MemoryMarshal.CreateSpan(ref Unsafe.As<PetPose, double>(ref pose), All);

    public void Ease(PetPose goal, double dt)
    {
        double slow = 1 - Exp(-dt * 9), quick = 1 - Exp(-dt * 34); var mine = Numbers(ref this); var its = Numbers(ref goal);
        for (var i = 1; i < All; i++) mine[i] += (its[i] - mine[i]) * (i <= Slow ? slow : quick);
        Phase = goal.Phase;
    }
    public static bool Near(PetPose a, PetPose b)
    {
        var one = Numbers(ref a); var two = Numbers(ref b);
        for (var i = 1; i < All; i++) if (Abs(one[i] - two[i]) >= 0.012) return false;
        return true;
    }
}

internal static class PetArt
{
    /// The room a pet needs around its feet, wings and leaps included.
    public static readonly Rect Box = new(-23, -3, 46, 36);

    /// The few things Core Graphics did for the original.
    private readonly struct Pen2
    {
        private readonly DrawingContext _c;
        public Pen2(DrawingContext context) => _c = context;
        public void Fill(Geometry shape, uint top, uint low) => _c.DrawGeometry(Shade(top, low), null, shape);
        public void Oval(double x, double y, double rx, double ry, uint top, uint low) => _c.DrawEllipse(Shade(top, low), null, new V(x, y), rx, ry);
        public void Dot(double x, double y, double rx, double ry, uint color, double alpha = 1) => _c.DrawEllipse(Flat(color, alpha), null, new V(x, y), Max(0, rx), Max(0, ry));
        public void Line(uint color, double width, V a, V b, double alpha = 1) => _c.DrawLine(Stroke(color, width, alpha), a, b);
        public void Curve(uint color, double width, V a, V control, V b)
        {
            var path = new StreamGeometry(); using (var g = path.Open()) { g.BeginFigure(a, false, false); g.QuadraticBezierTo(control, b, true, false); }
            _c.DrawGeometry(null, Stroke(color, width, 1), path);
        }
        public void Clip(Geometry shape) => _c.PushClip(shape);
        public void Move(double x, double y) => _c.PushTransform(new TranslateTransform(x, y));
        public void Turn(double radians) => _c.PushTransform(new RotateTransform(radians * 180 / PI));
        public void Scale(double x, double y) => _c.PushTransform(new ScaleTransform(x, y));
        public void Pop(int count = 1) { while (count-- > 0) _c.Pop(); }
    }
    private static readonly Dictionary<(uint, uint), Brush> Shades = new();
    private static readonly Dictionary<(uint, double, double), Pen> Strokes = new();
    private static Color Rgb(uint hex, double alpha = 1) => Color.FromArgb((byte)Round(alpha * 255), (byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
    private static Brush Flat(uint hex, double alpha) { var key = (hex, 0xFF000000 | (uint)Round(alpha * 255)); if (!Shades.TryGetValue(key, out var brush)) { brush = new SolidColorBrush(Rgb(hex, alpha)); brush.Freeze(); Shades[key] = brush; } return brush; }
    /// Light from above, so nothing looks like a flat sticker.
    private static Brush Shade(uint top, uint low)
    {
        if (top == low) return Flat(top, 1);
        if (!Shades.TryGetValue((top, low), out var brush)) { brush = new LinearGradientBrush(Rgb(low), Rgb(top), new V(0, 0), new V(0, 1)); brush.Freeze(); Shades[(top, low)] = brush; }
        return brush;
    }
    private static Pen Stroke(uint hex, double width, double alpha) { if (!Strokes.TryGetValue((hex, width, alpha), out var pen)) { pen = new Pen(new SolidColorBrush(Rgb(hex, alpha)), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; pen.Freeze(); Strokes[(hex, width, alpha)] = pen; } return pen; }

    private static V P(double x, double y) => new(x, y);
    private static double Mix(double a, double b, double t) => a + (b - a) * t;
    private static V Mix(V a, V b, double t) => new(Mix(a.X, b.X, t), Mix(a.Y, b.Y, t));

    /// A soft limb: circles along a line, joined by straight sides, so it can change thickness.
    private static Geometry Chain(ReadOnlySpan<V> points, ReadOnlySpan<double> radii)
    {
        var path = new StreamGeometry { FillRule = FillRule.Nonzero };
        using var g = path.Open();
        for (var i = 0; i + 1 < points.Length; i++)
        {
            V a = points[i], b = points[i + 1]; double ra = Max(0.01, radii[i]), rb = Max(0.01, radii[i + 1]), d = Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            if (d <= Abs(ra - rb) + 0.001) // one circle swallows the other
            {
                var (o, r) = ra > rb ? (a, ra) : (b, rb);
                g.BeginFigure(P(o.X + r, o.Y), true, true); g.ArcTo(P(o.X - r, o.Y), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false); g.ArcTo(P(o.X + r, o.Y), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false); continue;
            }
            double way = Atan2(b.Y - a.Y, b.X - a.X), side = Acos((ra - rb) / d);
            V At(V o, double r, double angle) => P(o.X + Cos(angle) * r, o.Y + Sin(angle) * r);
            g.BeginFigure(At(a, ra, way + side), true, true); g.ArcTo(At(a, ra, way - side), new Size(ra, ra), 0, side < PI / 2, SweepDirection.Clockwise, false, false);
            g.LineTo(At(b, rb, way - side), false, false); g.ArcTo(At(b, rb, way + side), new Size(rb, rb), 0, side > PI / 2, SweepDirection.Clockwise, false, false);
        }
        return path;
    }
    private static Geometry Chain(V a, V b, double ra, double rb) => Chain(stackalloc[] { a, b }, stackalloc[] { ra, rb });
    private static Geometry Chain(V a, V b, V c, double ra, double rb, double rc) => Chain(stackalloc[] { a, b, c }, stackalloc[] { ra, rb, rc });
    private static Geometry Shape(V start, params (V Control, V End)[] sides)
    {
        var path = new StreamGeometry(); using (var g = path.Open()) { g.BeginFigure(start, true, true); foreach (var (control, end) in sides) g.QuadraticBezierTo(control, end, false, false); }
        return path;
    }
    private static (V, V) Straight(V to) => (to, to);

    /// A tail: each joint turns a little more than the last, so it swings like a whip.
    private static (Geometry Path, Geometry Tip) TailPath(V from, double angle, double bend, double wag, double length, double r0, double r1)
    {
        const int n = 8; Span<V> points = stackalloc V[n + 1]; Span<double> radii = stackalloc double[n + 1]; points[0] = from; var heading = angle;
        for (var i = 0; i <= n; i++)
        {
            var f = i / (double)n; radii[i] = Mix(r0, r1, Sin(Min(1, f * 1.25) * PI / 2)) * (f > 0.82 ? 1 - (f - 0.82) * 2.4 : 1);
            if (i == 0) continue;
            heading += bend / n + wag * f * 0.42; points[i] = P(points[i - 1].X + Cos(heading) * length / n, points[i - 1].Y + Sin(heading) * length / n);
        }
        return (Chain(points, radii), Chain(points[6..], radii[6..]));
    }

    private static void Eye(Pen2 c, double x, double y, double r, double shut, uint ink = 0x1B1518, uint lid = 0x1B1518)
    {
        if (shut > 0.6) { c.Curve(lid, 0.75, P(x - r, y + 0.15), P(x, y - r * 0.9), P(x + r, y + 0.15)); return; }
        var h = r * 1.18 * (1 - shut); c.Dot(x, y, r, h, ink);
        if (h > 0.6) c.Dot(x + r * 0.32, y + h * 0.42, r * 0.36, r * 0.36, 0xFFFFFF, 0.95);
    }

    /// Where a foot is in its stride: planted and moving back, then lifted and brought forward.
    private static V Foot(double phase, double reach, double lift)
    {
        const double planted = 0.58; var f = phase - Floor(phase);
        if (f < planted) return P(Mix(reach, -reach, f / planted), 0);
        double s = (f - planted) / (1 - planted), e = s * s * (3 - 2 * s); return P(Mix(-reach, reach, e), Sin(s * PI) * lift);
    }

    public static void Draw(PetKind kind, PetPose p, DrawingContext context)
    {
        var c = new Pen2(context);
        c.Move(0, p.Lift); c.Turn(kind == PetKind.Penguin ? 0 : p.Roll * 0.6); c.Scale(1 + p.Squash * 0.5, 1 - p.Squash);
        switch (kind) { case PetKind.Bunny: Bunny(p, c); break; case PetKind.Parrot: Parrot(p, c); break; case PetKind.Penguin: Penguin(p, c); break; default: Four(kind, p, c); break; }
        c.Pop(3);
    }

    // Cat, dog, wolf

    private sealed record Build(double Length, double Leg, double Hip, double Chest, double LegWidth, double Head, V Neck, uint Top, uint Low, uint Far, uint Pale, uint Sock, double Stride);
    private static readonly Build CatBuild = new(8.4, 3.7, 3.1, 2.8, 1.9, 4.3, new V(2.5, 3.7), 0xFFB45C, 0xEE8A2F, 0xC96C1F, 0xFFF1DF, 0xFFF1DF, 2.7),
        DogBuild = new(9.0, 3.5, 3.2, 3.4, 2.2, 4.4, new V(2.7, 4.1), 0xFFFDF8, 0xE6DCCF, 0xBFB2A4, 0xFFFFFF, 0xFFFFFF, 3.3),
        WolfBuild = new(10.2, 4.6, 3.1, 3.7, 2.0, 4.1, new V(3.3, 3.5), 0x9FB0C6, 0x6B7D96, 0x4C5B71, 0xEEF3F9, 0xD5DEE9, 3.6);

    private static void Four(PetKind kind, PetPose p, Pen2 c)
    {
        bool cat = kind == PetKind.Cat, dog = kind == PetKind.Dog; var q = cat ? CatBuild : dog ? DogBuild : WolfBuild;
        // Shoulders and hips. Everything else hangs off these two points.
        V hip = P(-q.Length / 2, q.Leg + q.Hip * 0.62), chest = P(q.Length / 2, q.Leg + q.Chest * 0.62);
        var sway = p.Step * Sin(p.Phase * 4 * PI) * 0.32; hip.Y += sway; chest.Y -= sway;
        double s = p.Sit, l = Max(p.Lie, p.Curl);
        hip = Mix(hip, P(-q.Length * 0.30, q.Hip * 0.98), s); chest = Mix(chest, P(q.Length * 0.17, q.Leg + q.Chest * 1.28), s);
        hip = Mix(hip, P(-q.Length * 0.44, q.Hip * 0.95), l); chest = Mix(chest, P(q.Length * 0.42, q.Chest * 0.92), l);
        hip = Mix(hip, P(-q.Length * 0.26, q.Hip * 1.12), p.Curl); chest = Mix(chest, P(q.Length * 0.20, q.Chest), p.Curl);
        chest.Y = Mix(chest.Y, q.Chest * 0.98, p.Bow); chest.X += p.Bow * 1.4; hip.Y += p.Bow * 0.7;
        if (p.Pitch != 0)
        {
            var m = Mix(hip, chest, 0.35); double cs = Cos(p.Pitch), sn = Sin(p.Pitch);
            V Turn(V a) => P(m.X + (a.X - m.X) * cs - (a.Y - m.Y) * sn, m.Y + (a.X - m.X) * sn + (a.Y - m.Y) * cs);
            hip = Turn(hip); chest = Turn(chest);
        }

        // Tail, behind everything.
        uint tailTop = dog ? 0xA9673Au : q.Top, tailLow = dog ? 0x8E512Bu : q.Low;
        if (p.Curl < 0.5)
        {
            var root = P(hip.X - q.Hip * 0.72, hip.Y + q.Hip * 0.42);
            var t = cat ? TailPath(root, 2.75 - p.Tail + s * 0.35, -1.5 - p.Tail * 0.5, p.Wag, 11.5, 1.15, 0.95) : dog ? TailPath(root, 2.35 - p.Tail * 0.6, -1.0, p.Wag, 7.4, 1.35, 1.15) : TailPath(root, 3.75 - p.Tail * 1.15, -0.35, p.Wag, 9.6, 1.3, 2.25);
            c.Fill(t.Path, tailTop, tailLow); c.Fill(t.Tip, cat ? 0xD9741Fu : q.Pale, cat ? 0xC9641Au : q.Pale);
        }

        void Leg(bool front, bool near)
        {
            var turn = near ? 0.0 : 0.5; var own = front ? chest : hip;
            var phase = p.Phase + Mix(front ? turn + 0.25 : turn, front ? 0.42 + turn * 0.16 : turn * 0.16, p.Bound);
            var g = Foot(phase, q.Stride * p.Step * Mix(1, 1.5, p.Bound), 2.1 * p.Step); var dx = (front ? 0.7 : -0.5) + (near ? 0.55 : -0.75);
            V top = P(own.X + dx, own.Y - (front ? q.Chest : q.Hip) * 0.30), toe = P(own.X + dx + (front ? 0.2 : -0.1) + g.X, 0.85 + g.Y);
            if (p.Lift > 0.4) { toe.X += (front ? 1 : -1) * Min(2.6, p.Lift * 0.5); toe.Y += Min(1.6, p.Lift * 0.3); }
            if (front)
            {
                toe.X = Mix(toe.X, chest.X + (near ? 1.5 : 0.5), s); toe.X = Mix(toe.X, chest.X + 3.4 + (near ? 0.5 : -0.4), Max(l, p.Bow));
                if (near && p.Paw > 0) toe = Mix(toe, P(chest.X + q.Neck.X + 2.2, chest.Y + 1.4), p.Paw); // up to the mouth
            }
            else { toe.X = Mix(toe.X, hip.X + 3.5 + (near ? 0.3 : -0.5), Max(s, l)); top = Mix(top, P(hip.X + 0.4, hip.Y * 0.8), Max(s, l)); }
            var bend = (front ? 0.35 : -0.75) * (1 - Max(s, l)) + g.Y * (front ? 0.55 : -0.25); var knee = P((top.X + toe.X) / 2 + bend, (top.Y + toe.Y) / 2 + 0.15); var w = q.LegWidth / 2;
            var coat = near ? q.Low : q.Far; var sock = near ? q.Sock : q.Far;
            c.Fill(Chain(top, knee, toe, w * 1.25, w * 1.02, w * 0.92), coat, coat); c.Fill(Chain(Mix(knee, toe, 0.72), toe, w * 0.98, w * 0.98), sock, sock); c.Dot(toe.X + 0.45, toe.Y - 0.12, w * 1.22, w * 0.86, sock);
        }
        Leg(false, false); Leg(true, false);

        var mid = P((hip.X + chest.X) / 2, (hip.Y + chest.Y) / 2 + 0.15 + p.Curl * 0.7);
        var body = Chain(hip, mid, chest, q.Hip, (q.Hip + q.Chest) / 2 * (cat ? 0.93 : 0.95) + p.Curl * 0.5, q.Chest);
        if (s < 0.5 && l < 0.5) Leg(false, true);
        c.Fill(body, q.Top, q.Low); c.Clip(body);
        if (cat)
            for (var i = 0; i < 3; i++)
            {
                var a = Mix(hip, chest, 0.12 + i * 0.27); double nx = -(chest.Y - hip.Y), ny = chest.X - hip.X, n = Max(0.01, Sqrt(nx * nx + ny * ny));
                c.Line(0xD06C1C, 0.95, P(a.X + nx / n * 4, a.Y + ny / n * 4), P(a.X + nx / n * 0.9 - 0.3, a.Y + ny / n * 0.9), 0.85);
            }
        else if (dog) c.Dot(Mix(hip.X, chest.X, 0.22), Mix(hip.Y, chest.Y, 0.22) + 1.6, 3.3, 2.5, 0xA9673A);
        else c.Fill(Chain(P(hip.X, hip.Y + 2.4), P(mid.X, mid.Y + 2.6), P(chest.X, chest.Y + 2.9), 1.5, 1.7, 1.9), 0x627289, 0x64758D);
        c.Dot(chest.X + 1.5, chest.Y - 1.1, 2.4, 2.9, cat ? 0xFFF1DF : q.Pale, cat ? 0.95 : 1); c.Pop();
        if (s >= 0.5 || l >= 0.5) { Leg(false, true); c.Dot(hip.X + 0.7, hip.Y - 0.1, q.Hip * 0.92, q.Hip * 0.95, q.Low); }
        Leg(true, true);
        if (p.Curl >= 0.5) // tail wrapped round the front
            c.Fill(Chain(stackalloc[] { P(hip.X - 2.2, 2.2), P(hip.X + 0.5, 1.2), P(chest.X, 1.0), P(chest.X + 3, 1.5) }, cat ? stackalloc[] { 1.1, 1.15, 1.1, 0.9 } : stackalloc[] { 1.3, 1.8, 1.8, 1.2 }), tailTop, tailLow);

        var h = P(chest.X + q.Neck.X + p.Reach, chest.Y + q.Neck.Y - p.Drop);
        h.X = Mix(h.X, chest.X + q.Neck.X * 0.55, s); h.Y = Mix(h.Y, chest.Y + q.Neck.Y * 0.98 - p.Drop, s);
        h = Mix(h, P(chest.X + 2.8, q.Head * 0.86), Max(0, l - s * 0.2) * (0.45 + 0.55 * p.Shut)); h = Mix(h, P(chest.X + 1.9, q.Head * 0.92), p.Curl); h.Y = Max(h.Y, q.Head * 0.80);
        var throat = P(chest.X + 0.3, chest.Y + 0.5);
        if (!cat || s > 0.2) c.Fill(Chain(throat, h, q.Chest * 0.78, q.Head * 0.62), q.Top, q.Low);
        if (dog && p.Curl < 0.5) // collar
        {
            var n = Mix(throat, h, 0.42); c.Curve(0xF0483E, 1.25, P(n.X - 2.3, n.Y + 0.9), P(n.X + 0.6, n.Y - 1.1), P(n.X + 2.5, n.Y - 1.0)); c.Dot(n.X + 1.9, n.Y - 1.8, 0.75, 0.75, 0xFFCF4A);
        }
        c.Move(h.X, h.Y); c.Turn(p.Look);
        if (cat) CatHead(q, p, c); else if (dog) DogHead(q, p, c); else WolfHead(q, p, c);
        c.Pop(2);
        if (p.Paw > 0.5) Leg(true, true);
    }

    private static void Ear(Pen2 c, double x, double y, double w, double h, double lean, uint color, uint? inner)
    {
        Geometry Tri(double k) => Shape(P(x - w * k, y), (P(x - w * 0.72 * k + lean * 0.4, y + h * 0.72 * k), P(x + lean, y + h * k)), (P(x + w * 0.8 * k + lean * 0.4, y + h * 0.62 * k), P(x + w * k, y - 0.3)));
        c.Fill(Tri(1), color, color); if (inner is { } pink) c.Fill(Tri(0.55), pink, pink);
    }

    private static void CatHead(Build q, PetPose p, Pen2 c)
    {
        var e = p.Ears * 0.5; Ear(c, -2.0, 2.3, 1.75, 3.7, -0.7 + e, q.Low, 0xF7A7A0); Ear(c, 2.0, 2.4, 1.75, 3.7, 0.6 + e, q.Top, 0xFFBFB6);
        c.Oval(0, 0, 4.55, 3.85, q.Top, q.Low); foreach (var x in stackalloc[] { -0.6, 0.6, 1.8 }) c.Line(0xD06C1C, 0.8, P(x, 3.55), P(x + 0.05, 2.3));
        c.Dot(1.5, -1.5, 2.25, 1.6, q.Pale); Eye(c, -0.75, 0.35, 0.92, p.Shut); Eye(c, 3.05, 0.35, 0.86, p.Shut); c.Dot(1.45, -0.72, 0.62, 0.45, 0xF0797A);
        if (p.Mouth > 0.15) c.Dot(1.5, -1.95, 0.75, 0.95 * p.Mouth, 0x8C2F39);
        if (p.Tongue > 0.1) c.Dot(1.7, -2.1 - 0.5 * p.Tongue, 0.7, 0.9 * p.Tongue, 0xFF8FA0);
        foreach (var (y, d) in stackalloc[] { (-0.9, 0.45), (-1.6, -0.35) }) { c.Line(0xFFFFFF, 0.32, P(-1.0, y), P(-4.6, y + d), 0.55); c.Line(0xFFFFFF, 0.32, P(3.6, y), P(6.0, y + d), 0.55); }
    }

    private static void DogHead(Build q, PetPose p, Pen2 c)
    {
        const uint brown = 0xA9673A, dark = 0x8E512B; var up = p.Ears * 2.6;
        void Flop(double x, double side, uint a, uint b) => c.Fill(Chain(P(x, 2.9), P(x + side * 1.7, 1.9 + up * 0.7), P(x + side * 2.1, -1.3 + up * 1.6), 1.2, 1.55, 1.35), a, b);
        Flop(2.5, 0.75, dark, dark); c.Oval(0, 0.1, 4.3, 3.95, q.Top, q.Low);
        c.Clip(new EllipseGeometry(P(0, 0.1), 4.3, 3.95)); c.Dot(-2.1, 1.5, 3.1, 3.1, brown); c.Dot(4.0, 1.9, 1.7, 2.6, brown); c.Pop();
        if (p.Mouth > 0.1) c.Dot(3.1, -2.2 - p.Mouth * 0.5, 1.6, 1.0 + p.Mouth * 0.4, 0x7D2C34);
        if (p.Tongue > 0.1) c.Fill(Chain(P(3.2, -2.1), P(3.5, -2.6 - 2.0 * p.Tongue), 0.85, 0.95), 0xFF93A2, 0xF4697D);
        c.Oval(3.0, -0.95, 2.75, 1.85, 0xFFFFFF, 0xEFE7DC); c.Dot(4.85, -0.05, 1.0, 0.8, 0x2A1F22); c.Dot(5.0, 0.25, 0.3, 0.18, 0xFFFFFF, 0.7);
        Eye(c, -0.35, 0.85, 0.95, p.Shut, lid: 0x2A1A12); Eye(c, 3.1, 1.3, 0.85, p.Shut, lid: 0x2A1A12); Flop(-2.3, -0.85, brown, dark);
    }

    private static void WolfHead(Build q, PetPose p, Pen2 c)
    {
        var e = p.Ears * 0.6; Ear(c, -1.0, 2.3, 1.45, 4.0, -0.5 + e, 0x4C5B71, null); Ear(c, 1.5, 2.2, 1.45, 4.0, 0.1 + e, q.Low, 0x3F4C60);
        // Ruff, then the skull, then a long muzzle.
        foreach (var (x, y, r) in stackalloc[] { (-3.1, -1.2, 2.0), (-2.2, -2.5, 1.9), (-3.3, 0.6, 1.8) }) c.Dot(x, y, r, r, q.Low);
        c.Oval(0, 0, 3.95, 3.45, q.Top, q.Low); c.Dot(-0.7, -1.9, 2.7, 1.5, q.Pale); var open = p.Mouth;
        if (open > 0.1) { c.Fill(Shape(P(1.2, -1.4), Straight(P(6.0, -1.6 - open * 1.6)), (P(3.6, -4.2), P(1.0, -3.2))), 0xDCE5EF, 0xC3CEDB); c.Dot(3.2, -1.7 - open * 0.4, 1.9, 0.75 * open, 0x7D2C34); }
        c.Fill(Shape(P(1.4, 1.5), (P(4.2, 1.0), P(7.1, -0.3)), (P(7.4, -1.6), P(5.9, -1.75)), (P(3.4, -2.6), P(0.8, -2.4))), q.Top, q.Pale);
        c.Dot(6.75, -0.35, 0.92, 0.74, 0x20242C); c.Dot(6.9, -0.08, 0.28, 0.16, 0xFFFFFF, 0.6); c.Dot(1.55, 0.65, 1.25, 0.95, 0xE8EEF6, 0.85);
        if (p.Shut > 0.6) { Eye(c, 1.6, 0.6, 0.85, p.Shut); return; }
        c.Dot(1.6, 0.6, 0.9, 0.85 * (1 - p.Shut), 0xFFC53D); c.Dot(1.8, 0.6, 0.46, 0.6 * (1 - p.Shut), 0x1B1518); c.Dot(1.95, 0.85, 0.2, 0.2, 0xFFFFFF);
    }

    private static void Bunny(PetPose p, Pen2 c)
    {
        const uint top = 0xF3EBF4, low = 0xCDBFD3, far = 0xA797AF, pale = 0xFFFBFF, pink = 0xF6A9B8; double s = p.Sit, air = Min(1, p.Lift / 3);
        V hip = P(-2.6 + s, 4.0), chest = P(2.2 - s * 1.6, 4.3 + s * 2.6); double cs = Cos(p.Pitch), sn = Sin(p.Pitch);
        V Turn(V a) => P(a.X * cs - (a.Y - 4) * sn, 4 + a.X * sn + (a.Y - 4) * cs);
        hip = Turn(hip); chest = Turn(chest); hip.Y -= p.Lie * 0.6; chest.Y -= p.Lie * 1.4;
        c.Dot(hip.X - 3.8, hip.Y + 0.7 + p.Wag, 1.75, 1.75, pale); // cotton tail
        void Back(bool near)
        {
            var o = near ? 0.4 : -0.7; var color = near ? low : far; var foot = near ? pale : far;
            var heel = Mix(P(hip.X - 0.6 + o, 1.0), P(hip.X - 3.4 + o, hip.Y - 3.0), air); var toe = Mix(P(heel.X + 3.4, 0.85), P(heel.X - 2.0, heel.Y - 1.2), air);
            c.Fill(Chain(P(hip.X + o * 0.4, hip.Y - 0.6), heel, 1.7, 1.0), color, color); c.Fill(Chain(heel, toe, 0.95, 0.9), foot, foot);
        }
        void Front(bool near)
        {
            var o = near ? 0.5 : -0.5; var toe = Mix(P(chest.X + 0.9 + o, 0.85), P(chest.X + 3.0 + o, chest.Y - 2.6), air);
            toe = Mix(toe, P(chest.X + 1.9 + o, chest.Y - 0.6), Max(s * 0.9, 0) * (1 - p.Paw)); toe = Mix(toe, P(chest.X + 3.0 + o, chest.Y + 2.1), p.Paw);
            c.Fill(Chain(P(chest.X + 0.6 + o * 0.5, chest.Y - 0.9), toe, 1.05, 0.85), near ? low : far, near ? pale : far);
        }
        Back(false); Front(false);
        var body = Chain(hip, chest, 3.75, 2.95); c.Fill(body, top, low); c.Clip(body); c.Dot(chest.X + 1.4, chest.Y - 1.2, 2.2, 2.9, pale); c.Pop();
        c.Dot(hip.X + 0.3, hip.Y - 0.7, 2.7, 2.6, low); c.Dot(hip.X + 0.2, hip.Y - 0.3, 2.5, 2.3, 0xDDD1E1); Back(true);

        c.Move(chest.X + 2.3 + p.Reach - s * 0.6 - p.Lie * 0.2, chest.Y + 3.6 - p.Drop); c.Turn(p.Look);
        // Ears trail behind a hop and swing past upright as it lands.
        void Lug(double x, double a, uint color, bool inner)
        {
            var angle = 1.75 - p.Ears * 1.05 + a; V root = P(x, 2.6), tip = P(root.X + Cos(angle) * 7.4, root.Y + Sin(angle) * 7.4), bend = P(root.X + Cos(angle - 0.16) * 4, root.Y + Sin(angle - 0.16) * 4);
            c.Fill(Chain(root, bend, tip, 0.95, 1.55, 0.85), color, color); if (inner) c.Fill(Chain(Mix(root, bend, 0.35), bend, Mix(bend, tip, 0.7), 0.4, 0.8, 0.4), pink, pink);
        }
        Lug(-0.1, -0.22, low, false); Lug(-1.3, 0.16, top, true);
        c.Oval(0, 0, 4.0, 3.55, top, low); c.Dot(2.4, -1.25, 1.95, 1.5, pale); c.Dot(0.35, -1.35, 1.1, 0.7, 0xF9B9C6, 0.75);
        Eye(c, 1.0, 0.55, 1.0, p.Shut, 0x2B1B2C, 0x4A3650); c.Dot(3.75, -0.45 + p.Mouth * 0.35, 0.62, 0.48, 0xEF7C93); c.Pop(2);
        Front(true);
    }

    private static void Parrot(PetPose p, Pen2 c)
    {
        const uint red = 0xFF5A4B, deep = 0xD92F33, yellow = 0xFFC93C, blue = 0x3D8BFF, navy = 0x2560D6; var fly = p.Wing;
        c.Move(0, 7.2); c.Turn(-fly * 0.95 + p.Pitch + p.Roll * 0.3); c.Move(0, -7.2);
        // Feathers of an open wing, from the shoulder, longest at the front.
        void Wing(bool near)
        {
            var root = P(0.4, 9.0); var beat = p.Flap + (near ? 0 : 0.18);
            for (var i = 5; i >= 0; i--)
            {
                double f = i / 5.0, angle = PI + 0.95 - (beat + 0.35) * 1.15 - f * 0.62 * fly, length = (11.0 - f * 4.0) * (0.35 + 0.65 * fly);
                var tip = P(root.X + Cos(angle) * length, root.Y + Sin(angle) * length); var color = near ? f < 0.35 ? blue : f < 0.7 ? yellow : red : navy;
                c.Fill(Chain(root, Mix(root, tip, 0.55), tip, 1.6, 1.75, 0.8), color, near ? f < 0.35 ? navy : color : navy);
            }
            c.Dot(root.X, root.Y, 2.2, 2.0, near ? red : navy);
        }
        if (fly > 0.25) Wing(false);
        foreach (var (dx, length, color) in stackalloc[] { (-0.6, 8.6, navy), (0.1, 7.8, blue), (0.8, 6.4, deep) })
        {
            var a = 4.05 + p.Tail * 0.35 + p.Wag * 0.2 - fly * 0.55; c.Fill(Chain(P(-1.4 + dx, 5.2), P(-1.4 + dx + Cos(a) * length, Max(0.7 - fly * 6, 5.2 + Sin(a) * length)), 1.35, 0.75), color, color);
        }
        if (fly < 0.6)
            foreach (var (x, o) in stackalloc[] { (-0.6, 0.5), (1.4, 0.0) })
            {
                var g = Foot(p.Phase + o, 1.5 * p.Step, 1.6 * p.Step); c.Line(0x8D93A3, 1, P(x, 3.4), P(x + g.X, 0.6 + g.Y)); c.Line(0x8D93A3, 1, P(x + g.X - 0.9, 0.5 + g.Y), P(x + g.X + 1.4, 0.5 + g.Y));
            }
        c.Fill(Chain(P(-0.5, 5.2), P(0.5, 8.3), P(1.0, 10.6), 3.0, 3.35, 2.7), red, deep);
        if (fly <= 0.25)
        {
            var w = P(-0.9, 8.9); c.Fill(Chain(w, P(-2.1, 6.0), P(-3.3, 3.0), 2.15, 2.0, 0.8), blue, navy); c.Fill(Chain(w, P(-1.6, 6.8), 2.0, 1.65), yellow, 0xF0A92B); c.Fill(Chain(P(-0.8, 9.4), P(-1.1, 8.2), 1.95, 1.75), red, deep);
        }
        else Wing(true);
        c.Pop(3);

        // The head stays level while the body tips, the way a bird's does.
        double t = -fly * 0.95 + p.Pitch; var r = P(1.4 + p.Reach, 5.6 - p.Drop);
        c.Move(r.X * Cos(t) - r.Y * Sin(t), 7.2 + r.X * Sin(t) + r.Y * Cos(t)); c.Turn(p.Look);
        if (p.Ears > 0.2) foreach (var (a, l) in stackalloc[] { (2.2, 3.6), (1.9, 4.2), (1.6, 3.6) }) c.Fill(Chain(P(-0.8, 2.4), P(-0.8 + Cos(a) * l * p.Ears, 2.4 + Sin(a) * l * p.Ears), 0.9, 0.5), yellow, yellow);
        c.Oval(0, 0, 3.6, 3.45, red, deep);
        // Beak: hooked, dark below.
        c.Fill(Shape(P(2.3, -0.9), (P(4.0, -0.8 - p.Mouth * 0.4), P(4.6, -2.0 - p.Mouth * 1.3)), (P(3.2, -3.1 - p.Mouth), P(1.9, -2.5))), 0x3A3F4C, 0x262A34);
        c.Fill(Hook, 0xFFF6E6, 0xE9D8BC); c.Dot(1.25, 0.1, 1.85, 1.75, 0xFFF9F2); Eye(c, 1.15, 0.45, 0.88, p.Shut); c.Pop(2);
    }
    private static readonly Geometry Hook = MakeHook();
    private static Geometry MakeHook() { var path = new StreamGeometry(); using (var g = path.Open()) { g.BeginFigure(P(2.2, 1.7), true, true); g.BezierTo(P(5.0, 2.2), P(6.4, -0.2), P(5.5, -2.4), false, false); g.QuadraticBezierTo(P(4.2, -0.9), P(2.3, -1.0), false, false); } path.Freeze(); return path; }

    private static void Penguin(PetPose p, Pen2 c)
    {
        const uint top = 0x6E88B4, low = 0x465C86, dark = 0x3A4D73, orange = 0xFFA62E; var g = p.Slide;
        // Feet stay flat on the floor while the body rocks over them.
        if (g < 0.5) foreach (var (x, o) in stackalloc[] { (-1.7, 0.0), (1.7, 0.5) }) { var f = Foot(p.Phase + o, 1.7 * p.Step, 1.5 * p.Step); c.Dot(x + f.X + 0.5, 0.75 + f.Y, 1.85, 0.85, orange); }
        // Tipping onto the belly: swing the body down and bring it back over the same spot.
        c.Turn(p.Roll + p.Pitch); c.Move(-g * 5.8, g * 3.7); c.Turn(-g * PI / 2 * 0.97);
        if (g >= 0.5) foreach (var x in stackalloc[] { -1.3, 1.5 }) c.Fill(Chain(P(x, 1.0), P(x + 0.2, -1.4 + p.Wag * 1.4 * (x > 0 ? 1 : -1)), 0.95, 1.15), orange, orange);
        c.Dot(-3.1, 1.7, 1.5, 0.9, dark);
        void Flipper(bool near) { double a = near ? -(1.95 - p.Flap * 1.25 - g * 0.1) : -(1.2 + p.Flap * 1.2), x = near ? -2.5 : 3.5; c.Fill(Chain(P(x, 8.6), P(x + Cos(a) * 5.2, 8.6 + Sin(a) * 5.2), 1.25, 0.75), near ? dark : low, dark); }
        Flipper(false);
        var body = Chain(P(0, 4.9), P(0.1, 8.2), P(0.5, 12.3), 4.5, 4.1, 3.45); c.Fill(body, top, low); c.Clip(body); c.Fill(Chain(P(1.7, 4.2), P(1.9, 8.3), 3.75, 3.1), 0xFFFFFF, 0xDDE7F5); c.Pop();
        // The head turns level when it's sliding, so it sees where it's going.
        c.Move(0.5, 12.4 - p.Drop); c.Turn(p.Look + g * 1.42);
        c.Oval(0, 0.1, 3.6, 3.45, top, low); c.Dot(1.55, -0.55, 2.0, 2.0, 0xFFFFFF); c.Dot(0.55, -1.0, 1.0, 0.75, 0xFFC2A8, 0.9); Eye(c, 1.35, 0.35, 0.92, p.Shut);
        if (p.Mouth > 0.1) c.Fill(Shape(P(2.7, -0.9), Straight(P(5.0, -1.2 - p.Mouth * 1.1)), Straight(P(2.5, -1.7))), 0xE58A1C, 0xE58A1C);
        c.Fill(Shape(P(2.8, 0.45), (P(5.0, 0.2), P(5.9, -0.85)), (P(4.0, -1.3), P(2.6, -1.2))), 0xFFBE55, orange); c.Pop(2);
        Flipper(true); c.Pop(3);
    }
}
