using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using static System.Math;

namespace Winisland.Island;

/// <summary>
/// What a pet does: a short script of steps, played one after another. No drawing and no
/// clock of its own, so it can be tested. Translated from Veylit's Pets.swift (MIT).
/// </summary>
internal sealed class PetActor
{
    internal enum Gait { Stroll, Trot, Sprint, Prowl, Lope, Hop, Waddle, Slide, Fly }
    internal delegate void Play(ref PetPose pose, double t, double seconds);
    internal delegate void Hold(ref PetPose pose);
    private abstract record Step;
    private sealed record Go(double To, Gait Gait) : Step;
    private sealed record Act(double Seconds, Play Play) : Step;
    private sealed record Rest(double Seconds) : Step;
    private sealed record Base(Hold? Change = null) : Step;
    private sealed record Face(double Way) : Step;
    private sealed record Ground(bool Down) : Step;
    private sealed record Gone : Step;

    /// Half the pet, so it stands clear of the round corners.
    private const double Body = 17;
    public PetKind Kind { get; }
    public double Width { get; set; } = 180;
    /// Little headroom: leaps and flights stay low.
    public bool Low { get; set; }
    public bool Music { get; set; }
    public Func<bool> Away { get; set; } = () => false;
    private PetPose _pose, _base;
    public PetPose Pose => _pose;
    public double X { get; private set; } = 20;
    /// Where it is turned to, -1 to 1, part way while turning.
    public double Facing { get; private set; } = 1;
    public bool FloorDown { get; private set; }
    public bool Asleep { get; private set; }
    public bool Visiting { get; private set; }
    public bool Finished { get; private set; }
    /// Seconds until it next has something to do. Nothing needs drawing before then.
    public double Pause { get; private set; }
    private double _turn = 1, _speed, _clock, _began, _from, _nextWalk = 6;
    private readonly List<Step> _steps = new();
    private Step? _step;
    private int _lastTrick = -1;
    private readonly Random _dice;

    public PetActor(PetKind kind, Random? dice = null) { Kind = kind; _dice = dice ?? new Random(); }
    private double Between(double a, double b) => a + (b - a) * _dice.NextDouble();
    private double Left => Body;
    private double Right => Max(Body, Width - Body);
    private bool OnLeft => X < Width / 2;

    /// Puts it at home at once, dropping whatever it was doing.
    public void Settle() { _steps.Clear(); _step = null; FloorDown = Finished = Visiting = false; Pause = _speed = 0; X = Clamp(X, Left, Right); _pose = _base; }
    /// Sitting still, for people who turned motion off.
    public void Still() { Settle(); _base = default; if (Kind is not (PetKind.Parrot or PetKind.Penguin)) _base.Sit = 1; _pose = _base; _turn = Facing = 1; Pause = double.PositiveInfinity; }
    /// Shows off as soon as it can: it was just chosen.
    public void Greet() => _nextWalk = _clock + 1.2;

    /// Walks in from one side and out of the other.
    public void Visit()
    {
        _steps.Clear(); Finished = Asleep = false; Visiting = true; _base = _pose = default; Pause = _speed = 0; _step = null;
        var left = _dice.Next(2) == 0; double start = left ? -22 : Width + 22, end = left ? Width + 22 : -22; X = start; _turn = Facing = left ? 1 : -1;
        var middle = start + (end - start) * Between(0.44, 0.56);
        var (walkIn, walkOut) = Kind switch { PetKind.Cat => (Gait.Stroll, Gait.Stroll), PetKind.Dog => (Gait.Sprint, Gait.Sprint), PetKind.Wolf => (Gait.Prowl, Gait.Lope), PetKind.Parrot => (Gait.Fly, Gait.Fly), PetKind.Bunny => (Gait.Hop, Gait.Hop), _ => (Gait.Waddle, Gait.Slide) };
        Step moment = Music ? new Act(3.6, Dance) : new Act(1.5, (ref PetPose p, double t, double s) => { var h = Held(t); p.Look = 0.3 * h; p.Ears = 0.4 * h; p.Wag = Sin(s * 9) * 0.5 * h; });
        _steps.AddRange(new Step[] { new Ground(true), new Go(middle, walkIn), moment, new Go(end, walkOut), new Ground(false), new Gone() });
    }

    /// Moves time on. Returns whether anything changed on screen.
    public bool Advance(double dt)
    {
        _clock += dt;
        if (Pause > 0) { Pause = Max(0, Pause - dt); if (Pause > 0) return false; dt = Min(dt, 1.0 / 60); } // the rest of a long wait isn't a leap forward
        var goal = _base; goal.Phase = _pose.Phase;
        if (_step is null) Begin(ref goal);
        if (_step is { } now && Perform(now, dt, ref goal)) _step = null;
        if (Low) goal.Lift *= 0.35;
        _pose.Ease(goal, dt);
        var before = Facing; Facing += (_turn - Facing) * (1 - Exp(-dt * 16)); if (Abs(_turn - Facing) < 0.02) Facing = _turn;
        if (_step is Rest rest && Facing == before && PetPose.Near(_pose, _base)) { var phase = _pose.Phase; _pose = _base; _pose.Phase = phase; Pause = Max(0.01, rest.Seconds - (_clock - _began)); }
        return true;
    }

    private void Begin(ref PetPose goal)
    {
        if (_steps.Count == 0) _steps.AddRange(Finished ? new Step[] { new Rest(3600) } : Plan());
        while (_steps.Count > 0)
        {
            var next = _steps[0]; _steps.RemoveAt(0); _began = _clock; _from = X; _speed = 0;
            switch (next)
            {
                case Base hold: _base = default; hold.Change?.Invoke(ref _base); var phase = goal.Phase; goal = _base; goal.Phase = phase; break;
                case Face face: _turn = face.Way; break;
                case Gone: Finished = true; break;
                case Ground ground: FloorDown = ground.Down; _step = new Act(ground.Down ? 0.42 : 0.3, (ref PetPose p, double t, double _) => p.Squash = 0.07 * Sin(t * PI)); return;
                default: _step = next; return;
            }
        }
        _step = new Rest(0.1);
    }

    private bool Perform(Step step, double dt, ref PetPose goal)
    {
        var t = _clock - _began;
        switch (step)
        {
            case Rest rest: return t >= rest.Seconds;
            case Act act: act.Play(ref goal, Min(1, t / act.Seconds), t); return t >= act.Seconds;
            case Go go: return Move(go.To, go.Gait, t, dt, ref goal);
            default: return true;
        }
    }

    private bool Move(double to, Gait gait, double t, double dt, ref PetPose p)
    {
        double left = Abs(to - X), way = to >= X ? 1 : -1, total = Max(1, Abs(to - _from)), done = 1 - left / total;
        _turn = way; if (Abs(Facing - way) > 0.5) return left < 0.5; // turn round first, then set off
        if (gait == Gait.Hop)
        {
            // All the travel happens in the air. Each hop is crouch, leap, land.
            const double air = 0.30, cycle = 0.42; double n = Max(1, Ceiling(total / 13)), hop = Min(n - 1, Floor(t / cycle)), f = t - hop * cycle, a = Clamp((f - 0.05) / air, 0, 1);
            X = _from + way * total / n * (hop + a); var flying = a is > 0 and < 1;
            p.Lift = Sin(a * PI) * 4.6; p.Pitch = flying ? Cos(a * PI) * 0.34 : 0; p.Ears = flying ? -0.35 - 0.6 * (1 - a) : 0.15; p.Squash = a == 0 ? 0.10 : a == 1 ? 0.12 : -0.05;
            if (t < n * cycle) return false;
            X = to; return true;
        }
        var (top, pull) = gait switch { Gait.Stroll => (23.0, 90.0), Gait.Trot => (46, 160), Gait.Sprint => (135, 330), Gait.Prowl => (17, 60), Gait.Lope => (82, 190), Gait.Waddle => (16, 90), Gait.Slide => (105, 105), _ => (88, 150) };
        // Speeds up, then slows in time to stop on the spot.
        _speed = Min(top, Min(_speed + pull * dt, Sqrt(2 * pull * left) + 3)); var dx = Min(left, _speed * dt); X += way * dx;
        var quick = Min(1, _speed / top); var turn = 2 * PI * _pose.Phase;
        var cycleLength = 2 * (Kind switch { PetKind.Cat => 2.7, PetKind.Dog => 3.3, PetKind.Wolf => 3.6, PetKind.Penguin => 1.7, _ => 1.5 }) / 0.58;
        switch (gait)
        {
            case Gait.Stroll: p.Step = 0.5 + 0.5 * quick; p.Tail = 0.85; p.Wag = Sin(t * 2.1) * 0.35; p.Ears = 0.2; break;
            case Gait.Trot: p.Step = 1.1; p.Lift = Abs(Sin(turn)) * 0.55; p.Tail = 0.8; p.Wag = Sin(t * 19) * 0.8; p.Ears = 0.12 + Sin(turn * 2) * 0.12; p.Tongue = 0.6; p.Mouth = 0.5; cycleLength *= 1.25; break;
            case Gait.Sprint:
                p.Step = 1.35; p.Bound = 1; p.Lift = Max(0, Sin(turn)) * 2.4; p.Pitch = Cos(turn) * 0.11; p.Ears = 0.55; p.Tongue = 0.9; p.Mouth = 0.8; p.Tail = 0.4; p.Wag = Sin(t * 9) * 0.3; cycleLength *= 3.1;
                if (left < 26) { p.Pitch = 0.17; p.Step = 0.3; p.Lift = 0; p.Ears = -0.1; p.Sit = 0.35; } // skids to a stop
                break;
            case Gait.Prowl: p.Step = 0.95; p.Drop = 3.4; p.Reach = 1.3; p.Tail = -0.35; p.Ears = 0.35; p.Lie = 0.22; p.Shut = 0.25; p.Wag = Sin(t * 1.3) * 0.15; break;
            case Gait.Lope: p.Step = 1.25; p.Bound = 0.75; p.Lift = Max(0, Sin(turn)) * 1.5; p.Pitch = Cos(turn) * 0.07; p.Tail = 0.5; p.Reach = 0.7; p.Ears = -0.3; cycleLength *= 2.5; break;
            case Gait.Waddle: p.Step = 1; p.Roll = Sin(turn) * 0.17; p.Flap = -0.55 + Sin(turn * 2) * 0.12; break;
            case Gait.Slide: p.Slide = left > 9 ? 1 : 0; p.Flap = -0.75; p.Wag = Sin(t * 14) * (1 - done); p.Look = 0.1; p.Lift = t < 0.24 ? Sin(t / 0.24 * PI) * 2.6 : 0; break;
            case Gait.Fly:
                p.Wing = left > 7 ? 1 : 0.3; p.Flap = Sin(t * 2 * PI * 5.2); p.Lift = Min(1, t * 4) * Min(1, left / 16) * (3.0 + Sin(done * PI) * 2.2) + p.Flap * -0.5; p.Pitch = 0.16 - done * 0.3; p.Mouth = done is > 0.4 and < 0.6 ? 0.8 : 0; break;
        }
        _pose.Phase += dx / (cycleLength * Max(0.4, p.Step)); p.Phase = _pose.Phase;
        return left - dx < 0.05;
    }

    // Scripts

    /// 0 to 1 to 0, holding in the middle.
    private static double Held(double t, double edge = 0.18) { var a = Min(1, Min(t, 1 - t) / edge); return a * a * (3 - 2 * a); }
    private static Step Do(double seconds, Play play) => new Act(seconds, play);
    private static Step Be(Hold? change = null) => new Base(change);
    private static Step Blink => Do(0.17, (ref PetPose p, double _, double _) => p.Shut = 1);

    private IEnumerable<Step> Plan()
    {
        if (Asleep)
        {
            if (Away()) return new[] { Do(2.6, (ref PetPose p, double t, double _) => p.Squash = 0.035 * Sin(t * PI)), new Rest(9) };
            Asleep = false;
            return new[] { Be(), Do(1.6, (ref PetPose p, double t, double _) => { var h = Held(t, 0.3); if (Kind is PetKind.Cat or PetKind.Dog or PetKind.Wolf) { p.Bow = h; p.Tail = h; } p.Shut = h; }), Do(1.3, (ref PetPose p, double t, double _) => { var h = Held(t, 0.3); p.Mouth = p.Shut = h; p.Look = 0.35 * h; p.Tongue = h * 0.5; }), new Rest(1) };
        }
        if (Away())
        {
            Asleep = true;
            return new[] { Do(1.5, (ref PetPose p, double t, double _) => { p.Mouth = p.Shut = Held(t, 0.3); p.Look = 0.3 * p.Mouth; }), Be((ref PetPose p) =>
            {
                p.Shut = 1; p.Lie = 1; p.Ears = -0.3; if (Kind is PetKind.Cat or PetKind.Dog or PetKind.Wolf) p.Curl = 1;
                if (Kind is PetKind.Penguin or PetKind.Parrot) { p.Lie = 0; p.Drop = 1.4; p.Look = -0.45; p.Squash = 0.06; }
            }), new Rest(4) };
        }
        // About to leave: wait for that, rather than starting something else.
        if (_nextWalk > _clock && _nextWalk - _clock < 1.3) return new[] { new Rest(_nextWalk - _clock + 0.02) };
        if (_clock >= _nextWalk)
        {
            _nextWalk = _clock + Between(14, 34); var span = Right - Left;
            if (span > 60) return new[] { Be() }.Concat(Crossing(X, OnLeft ? Between(Left + span * 0.6, Right) : Between(Left, Left + span * 0.4))).Append(new Rest(1));
        }
        if (_dice.NextDouble() >= 0.45) return _dice.NextDouble() < 0.3 ? new[] { new Rest(Between(2.5, 5.5)), Blink, new Rest(0.12), Blink } : new[] { new Rest(Between(2.5, 5.5)), Blink };
        var tricks = Tricks(); var i = _dice.Next(tricks.Length); if (i == _lastTrick) i = (i + 1) % tricks.Length; _lastTrick = i;
        return tricks[i].Append(new Rest(Between(2, 6)));
    }

    /// Each pet has its own way across.
    private Step[] Crossing(double a, double b)
    {
        double At(double f) => a + (b - a) * f;
        return Kind switch
        {
            // Unhurried, and stops half way because it can.
            PetKind.Cat => new[] { new Go(At(Between(0.42, 0.56)), Gait.Stroll), Be((ref PetPose p) => { p.Sit = 1; p.Tail = 0.2; }), Do(2.2, (ref PetPose p, double t, double s) => { p.Look = 0.34 * Held(t); p.Ears = 0.3; p.Wag = Sin(s * 3.2) * 0.5; p.Shut = t is > 0.62 and < 0.7 ? 1 : 0; }), Be(), new Go(b, Gait.Stroll) },
            // No brakes.
            PetKind.Dog => new[] { Do(0.55, (ref PetPose p, double t, double s) => { p.Bow = Held(t, 0.35); p.Wag = Sin(s * 26); p.Tail = 1; p.Tongue = 1; p.Mouth = 0.8; }), new Go(b, Gait.Sprint), Do(0.7, (ref PetPose p, double _, double s) => { p.Wag = Sin(s * 24); p.Tail = 0.8; p.Tongue = 1; p.Mouth = 0.7; }) },
            // Low and quiet, stops to listen, then goes.
            PetKind.Wolf => new[] { new Go(At(0.40), Gait.Prowl), Do(1.7, (ref PetPose p, double t, double _) => { var h = Held(t, 0.12); p.Look = Sin(t * 2 * PI) * 0.22; p.Ears = 0.6 * h; p.Drop = -0.6 * h; p.Tail = 0.1; }), new Go(b, Gait.Lope) },
            PetKind.Parrot => new[] { Do(0.4, (ref PetPose p, double t, double _) => { p.Squash = 0.13 * Held(t, 0.4); p.Drop = p.Squash * 12; p.Ears = 1; }), new Go(b, Gait.Fly), Do(0.45, (ref PetPose p, double t, double s) => { p.Wing = 0.55 * (1 - t); p.Flap = Sin(s * 24); p.Squash = 0.08 * (1 - t); p.Ears = 1 - t; }) },
            // Bursts, with a leap for no reason.
            PetKind.Bunny => new[] { new Go(At(0.30), Gait.Hop), Do(0.9, (ref PetPose p, double _, double s) => { p.Mouth = Sin(s * 46) * 0.5 + 0.5; p.Ears = Sin(s * 5) * 0.22; }), new Go(At(0.62), Gait.Hop), Binky, new Go(b, Gait.Hop) },
            // Too slow, so it lies down.
            _ => new[] { new Go(At(0.22), Gait.Waddle), Do(0.35, (ref PetPose p, double t, double _) => { p.Squash = 0.12 * t; p.Flap = 0.7 * t; }), new Go(At(0.90), Gait.Slide), Do(0.7, (ref PetPose p, double t, double s) => { p.Roll = Sin(s * 30) * 0.12 * (1 - t); p.Flap = Sin(s * 26) * (1 - t); }), new Go(b, Gait.Waddle) }
        };
    }

    /// On the beat, more or less.
    private void Dance(ref PetPose p, double t, double s)
    {
        double h = Held(t, 0.1), beat = s * 2 * PI * 1.95;
        p.Squash = (0.07 + 0.07 * Sin(beat)) * h; p.Look = Sin(beat / 2) * 0.24 * h; p.Wag = Sin(beat) * 0.8 * h; p.Tail = 0.7 * h; p.Ears = (0.3 + 0.3 * Sin(beat)) * h; p.Shut = 0.75 * h;
        if (Kind == PetKind.Parrot) { p.Drop = (1 + Sin(beat)) * 1.5 * h; p.Shut = 0; }
        if (Kind == PetKind.Penguin) { p.Flap = Sin(beat) * h; p.Roll = Sin(beat / 2) * 0.17 * h; }
    }
    private static Step Binky => Do(0.62, (ref PetPose p, double t, double _) => { double a = Clamp((t - 0.12) / 0.72, 0, 1), up = Sin(a * PI); p.Lift = up * 6.4; p.Roll = Sin(a * 2 * PI) * 0.75; p.Pitch = up * 0.35; p.Ears = -0.7 * up; p.Squash = a is 0 or 1 ? 0.14 : -0.07; });

    /// Little habits, for when it's at home.
    private Step[][] Tricks()
    {
        static void Sit(ref PetPose p) => p.Sit = 1;
        switch (Kind)
        {
            case PetKind.Cat: return new[]
            {
                new[] { Be((ref PetPose p) => { p.Sit = 1; p.Tail = 0.1; }), new Rest(0.4), Do(3.4, (ref PetPose p, double t, double s) => { var h = Held(t, 0.12); p.Paw = h * (0.86 + 0.14 * Sin(s * 9)); p.Look = -0.26 * h + Sin(s * 9) * 0.07 * h; p.Tongue = h * Max(0, Sin(s * 9)); p.Shut = 0.8 * h; }) }, // washes a paw
                new[] { Be(), Do(2.0, (ref PetPose p, double t, double _) => { var h = Held(t, 0.3); p.Bow = h; p.Tail = 1.1 * h; p.Shut = h; p.Mouth = h * 0.8; }) },
                new[] { Be((ref PetPose p) => { p.Lie = 1; p.Tail = -0.2; }), Do(3.0, (ref PetPose p, double _, double s) => p.Wag = Sin(s * 1.7) * 0.7), Blink },
                new[] { Be((ref PetPose p) => { p.Sit = 1; p.Tail = 0.1; }), Do(2.6, (ref PetPose p, double t, double s) => { p.Look = 0.5 * Held(t, 0.14); p.Ears = 0.4; p.Wag = t > 0.5 ? Sin(s * 11) * 0.5 : 0; }) } // sees something
            };
            case PetKind.Dog:
                var chase = new List<Step> { Be() }; // tail!
                for (var i = 0; i < 5; i++) { chase.Add(new Face(i % 2 == 0 ? -_turn : _turn)); chase.Add(Do(0.24, (ref PetPose p, double t, double _) => { p.Step = 1; p.Look = -0.25; p.Wag = 1; p.Tail = 1; p.Lift = Sin(t * PI) * 1.4; p.Mouth = 0.8; })); }
                chase.Add(Be(Sit)); chase.Add(Do(0.9, (ref PetPose p, double _, double s) => { p.Roll = Sin(s * 9) * 0.09; p.Tongue = 1; p.Mouth = 0.7; }));
                return new[]
                {
                    new[] { Be(Sit), Do(2.4, (ref PetPose p, double _, double s) => { p.Wag = Sin(s * 21); p.Tail = 0.6; p.Tongue = 0.8 + 0.2 * Sin(s * 16); p.Mouth = 0.6 + 0.2 * Sin(s * 16); p.Squash = 0.012 * Sin(s * 16); }) },
                    new[] { Be(Sit), Do(1.8, (ref PetPose p, double t, double _) => { p.Look = (t < 0.5 ? 0.34 : -0.26) * Held(t < 0.5 ? t * 2 : t * 2 - 1, 0.25); p.Ears = 0.8; }) }, // what was that?
                    chase.ToArray(),
                    new[] { Be(), Do(1.5, (ref PetPose p, double t, double s) => { p.Bow = Held(t); p.Wag = Sin(s * 25); p.Tail = 1; p.Tongue = 1; p.Mouth = 0.8; }) },
                    new[] { Be((ref PetPose p) => p.Lie = 1), Do(2.0, (ref PetPose p, double _, double s) => p.Wag = Sin(s * 6) * 0.6), Blink }
                };
            case PetKind.Wolf: return new[]
            {
                new[] { Be((ref PetPose p) => { p.Sit = 1; p.Tail = -0.1; }), new Rest(0.35), Do(3.3, (ref PetPose p, double t, double s) => { var h = Held(t, 0.2); p.Look = 0.98 * h; p.Mouth = h * (0.85 + 0.15 * Sin(s * 22)); p.Shut = h; p.Ears = -0.9 * h; p.Squash = -0.05 * h; p.Reach = -0.8 * h; }) }, // the howl
                new[] { Be(), Do(2.4, (ref PetPose p, double t, double s) => { var h = Held(t); p.Drop = 5.2 * h; p.Reach = 1.4 * h; p.Look = -0.32 * h + Sin(s * 12) * 0.04 * h; p.Tail = -0.2; }) }, // a scent
                new[] { Be((ref PetPose p) => { p.Sit = 1; p.Tail = -0.1; }), Do(2.2, (ref PetPose p, double t, double _) => { p.Look = Sin(t * 2 * PI) * 0.2; p.Ears = 0.55 * Held(t); }) },
                new[] { Be((ref PetPose p) => { p.Lie = 1; p.Tail = -0.4; }), Do(1.4, (ref PetPose p, double t, double _) => { p.Shut = 0.5 * Held(t); p.Wag = Sin(t * PI) * 0.4; }) }
            };
            case PetKind.Parrot: return new[]
            {
                new[] { Be(), Do(2.6, (ref PetPose p, double t, double s) => { p.Drop = (1 - Cos(s * 8.5)) * 1.7; p.Reach = p.Drop * 0.25; p.Ears = Held(t); p.Wag = Sin(s * 8.5) * 0.3; }) },
                new[] { Be(), Do(2.4, (ref PetPose p, double t, double s) => { var h = Held(t, 0.14); p.Look = -1.25 * h + Sin(s * 13) * 0.1 * h; p.Drop = 2.6 * h; p.Reach = -1.6 * h; p.Mouth = h * Max(0, Sin(s * 13)) * 0.6; p.Shut = 0.7 * h; }) },
                new[] { Be(), Do(1.1, (ref PetPose p, double t, double s) => { var h = Held(t); p.Wing = 0.9 * h; p.Flap = Sin(s * 26); p.Lift = h * 1.2; p.Ears = h; }) },
                new[] { Be(), Do(1.7, (ref PetPose p, double t, double s) => { p.Mouth = Max(0, Sin(s * 15)) * Held(t); p.Look = Sin(s * 5) * 0.13; p.Ears = 0.8 * Held(t); }) } // telling you about it
            };
            case PetKind.Bunny: return new[]
            {
                new[] { Be(), Do(1.6, (ref PetPose p, double _, double s) => p.Mouth = 0.5 + 0.5 * Sin(s * 44)) },
                new[] { Be(Sit), new Rest(0.25), Do(2.6, (ref PetPose p, double t, double s) => { var h = Held(t, 0.12); p.Paw = h * (0.75 + 0.25 * Sin(s * 14)); p.Look = -0.16 * h + Sin(s * 14) * 0.07; p.Shut = h; p.Ears = -0.25 * h; }) },
                new[] { Be(Sit), Do(2.2, (ref PetPose p, double t, double s) => { p.Look = 0.18 * Held(t); p.Ears = Sin(s * 4) * 0.25; p.Mouth = 0.5 + 0.5 * Sin(s * 40); }) },
                new[] { Be(), Binky, new Rest(0.2) },
                new[] { Be((ref PetPose p) => { p.Lie = 1; p.Ears = -0.55; }), new Rest(3), Blink }
            };
            default: return new[]
            {
                new[] { Be(), Do(1.7, (ref PetPose p, double t, double s) => { var h = Held(t); p.Flap = -1 + h + h * Sin(s * 21); p.Squash = -0.05 * h; p.Look = 0.25 * h; p.Mouth = 0.7 * h; }) },
                new[] { Be(), Do(2.3, (ref PetPose p, double t, double s) => { var h = Held(t); p.Look = -0.75 * h + Sin(s * 11) * 0.07 * h; p.Drop = 1.2 * h; p.Shut = 0.8 * h; p.Reach = 0.4; }) },
                new[] { Be(), Do(1.6, (ref PetPose p, double _, double s) => { p.Roll = Sin(s * 7) * 0.13; p.Flap = -0.6 + Sin(s * 7) * 0.3; }) },
                new[] { Be(), Do(0.5, (ref PetPose p, double t, double _) => { p.Lift = Sin(t * PI) * 2.6; p.Flap = Sin(t * PI); p.Squash = t is < 0.1 or > 0.9 ? 0.1 : 0; }), new Rest(0.15), Blink },
                new[] { Be(), Do(2.2, (ref PetPose p, double t, double _) => p.Look = Sin(t * 2 * PI) * 0.3) }
            };
        }
    }
}

/// <summary>
/// The pet of the resting island: at home when nothing is going on, or strolling through now and
/// then, on a strip that opens below, while music or something else has the island. It draws only
/// while something moves.
/// </summary>
internal sealed class PetView : FrameworkElement
{
    private readonly DispatcherTimer _doze = new(), _visit = new();
    private readonly TranslateTransform _at = new();
    private readonly Func<double, bool> _frame;
    private readonly Random _dice = new();
    private PetActor? _actor;
    private double _last;
    private bool _home, _company, _running, _music;
    /// How far the island grows to let it walk underneath. A hopping bunny needs room for its ears.
    public double Floor { get; private set; }
    public event Action? FloorChanged;

    public PetView()
    {
        Width = PetArt.Box.Width; Height = PetArt.Box.Height; IsHitTestVisible = false; HorizontalAlignment = HorizontalAlignment.Left; VerticalAlignment = VerticalAlignment.Top; RenderTransform = _at; Visibility = Visibility.Collapsed;
        _frame = OnFrame;
        _doze.Tick += (_, _) => { _doze.Stop(); if (_actor is null) return; _actor.Advance(_doze.Interval.TotalSeconds); Wake(); };
        _visit.Tick += (_, _) => { _visit.Stop(); Visit(); };
    }

    public PetKind? Kind => _actor?.Kind;
    public void Choose(PetKind? kind)
    {
        if (kind == Kind) return;
        Leave(); _actor = kind is { } chosen ? new PetActor(chosen) { Away = IdleForLong } : null; _actor?.Greet(); Show(_home, _company, _music, true); Schedule(true);
    }

    /// <summary>At home when the island is empty; company is something it may walk past.</summary>
    public void Show(bool home, bool company, bool music, bool force = false)
    {
        if (!force && home == _home && company == _company && music == _music) return;
        var was = _home; _home = home; _company = company; _music = music;
        if (_actor is null) { Stop(); return; }
        if (home) { if (!was || force || _actor.Visiting) { Leave(); _actor.Width = 180; _actor.Low = true; if (Motion.Reduced) _actor.Still(); else _actor.Settle(); Visibility = Visibility.Visible; InvalidateVisual(); Place(); Wake(); } }
        else if (!(company && _actor.Visiting)) { Leave(); Stop(); }
    }

    private void Schedule(bool first = false) { _visit.Stop(); if (_actor is null || Motion.Reduced) return; _visit.Interval = TimeSpan.FromSeconds(first ? 20 : 60 + _dice.NextDouble() * 50); _visit.Start(); }
    internal void Visit()
    {
        if (_actor is null) return;
        if (_home || !_company || _actor.Visiting) { Schedule(); return; }
        _actor.Music = _music; _actor.Width = 252; _actor.Low = false; _actor.Visit(); Visibility = Visibility.Visible; Wake();
    }
    private void Leave() { _actor?.Settle(); if (Floor == 0) return; Floor = 0; FloorChanged?.Invoke(); }
    private void Stop() { _running = false; _doze.Stop(); Visibility = Visibility.Collapsed; }

    private void Wake() { _doze.Stop(); if (_actor is null || Visibility != Visibility.Visible || _running) return; _running = true; _last = FrameClock.Now; FrameClock.Run(_frame); }
    private bool OnFrame(double now)
    {
        if (!_running || _actor is null) return false;
        var dt = Clamp(now - _last, 0, 0.05); if (dt < 1.0 / 70) return true; // sixty a second is plenty for something this small
        _last = now;
        if (_actor.Advance(dt)) { InvalidateVisual(); Place(); }
        var floor = !_actor.FloorDown ? 0 : _actor.Kind == PetKind.Bunny ? 27 : 21; if (floor != Floor) { Floor = floor; FloorChanged?.Invoke(); }
        if (_actor.Finished) { Leave(); Stop(); Schedule(); return false; }
        if (_actor.Pause <= 0.05) return true;
        _running = false; if (double.IsFinite(_actor.Pause)) { _doze.Interval = TimeSpan.FromSeconds(_actor.Pause); _doze.Start(); }
        return false;
    }

    private double _left, _bottom;
    /// Where the island's left edge and floor are at this moment of its animation.
    public void Follow(double left, double bottom) { _left = left; _bottom = bottom; if (Visibility == Visibility.Visible) Place(); }
    // The curve at the bottom eats the last point, so it stands just above it.
    private void Place() { if (_actor is null) return; _at.X = _left + _actor.X + PetArt.Box.X; _at.Y = _bottom - 1.5 - PetArt.Box.Bottom; }

    protected override void OnRender(DrawingContext context) { if (_actor is not null) Paint(context, _actor.Kind, _actor.Pose, _actor.Facing, 1); }
    internal static void Paint(DrawingContext context, PetKind kind, PetPose pose, double facing, double scale)
    {
        // Feet at the origin, y upwards, and mirrored while it looks left.
        context.PushTransform(new MatrixTransform((Abs(facing) < 0.12 ? facing < 0 ? -0.12 : 0.12 : facing) * scale, 0, 0, -scale, -PetArt.Box.X * scale, PetArt.Box.Bottom * scale));
        PetArt.Draw(kind, pose, context); context.Pop();
    }

    private static bool IdleForLong() { var info = new LastInput { Size = 8 }; return GetLastInputInfo(ref info) && unchecked((uint)Environment.TickCount - info.Time) > 180_000; }
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
}

/// <summary>A pet standing still, for choosing one.</summary>
internal sealed class PetPortrait : FrameworkElement
{
    private readonly PetKind? _kind;
    public PetPortrait(PetKind? kind) { _kind = kind; Height = 62; }
    protected override void OnRender(DrawingContext context)
    {
        context.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(89, 107, 191), Color.FromRgb(191, 115, 153), 45), null, new Rect(0, 0, ActualWidth, ActualHeight), 12, 12);
        var body = new Rect(ActualWidth / 2 - 34, 14, 68, 34); context.DrawRoundedRectangle(Ink.Solid(Color.FromArgb(225, 24, 22, 34)), new Pen(Ink.White(0.2), 0.8), body, 17, 17);
        if (_kind is not { } kind) return;
        const double scale = 1.3; context.PushTransform(new TranslateTransform(ActualWidth / 2 + PetArt.Box.X * scale, body.Bottom - 3 - PetArt.Box.Bottom * scale)); PetView.Paint(context, kind, default, 1, scale); context.Pop();
    }
}

internal sealed partial class IslandFeatures
{
    private static readonly (PetKind? Kind, string Name, string Detail)[] AllPets =
    {
        (null, "Ninguna", ""), (PetKind.Cat, "Gato", "Pasea, se lava y se para a mirar."), (PetKind.Dog, "Perro", "Corre, mueve la cola y se la persigue."), (PetKind.Wolf, "Lobo", "Avanza agachado y luego aúlla."),
        (PetKind.Parrot, "Loro", "Cruza volando y mueve la cabeza."), (PetKind.Bunny, "Conejo", "Da saltos, a veces de pura alegría."), (PetKind.Penguin, "Pingüino", "Camina a trompicones y se desliza de barriga.")
    };
    private void StartPets() { _settings.Changed += OnPetSettings; OnPetSettings(null, EventArgs.Empty); }
    private void OnPetSettings(object? sender, EventArgs args) => _island.Pet.Choose(Enum.TryParse<PetKind>(_settings.Current.Pet, out var kind) ? kind : null);

    private IEnumerable<UIElement> PetsPage()
    {
        var grid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, -12, 10) }; var plates = new Dictionary<string, Border>(); var about = SettingsKit.Text("", 12, FontWeights.Normal, Ink.Secondary); about.Margin = new Thickness(4, 0, 0, 0);
        void Mark()
        {
            var now = _settings.Current.Pet; foreach (var (id, plate) in plates) { plate.BorderBrush = id == now ? Ink.Primary : Brushes.Transparent; }
            var chosen = AllPets.First(pet => (pet.Kind?.ToString() ?? "") == now); about.Text = chosen.Kind is null ? "Una compañía pequeña para cuando la isla no tiene nada que decir." : chosen.Detail + " Se duerme si te vas, y de vez en cuando pasa por debajo mientras suena música.";
        }
        foreach (var (kind, name, _) in AllPets)
        {
            var id = kind?.ToString() ?? ""; var plate = new Border { CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(2), Padding = new Thickness(1), Child = new PetPortrait(kind) }; plates[id] = plate;
            var label = Glyphs.Label(name, 12.5, FontWeights.Medium); label.HorizontalAlignment = HorizontalAlignment.Center; label.Margin = new Thickness(0, 6, 0, 0);
            var button = new IslandButton(ButtonLook.Bare, double.NaN, double.NaN, new StackPanel { Children = { plate, label } }, name) { Margin = new Thickness(0, 0, 12, 14), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) => { Save(s => s with { Pet = id }); Mark(); }; grid.Children.Add(button);
        }
        Mark(); yield return grid; yield return about;
    }

    internal string DebugPet(string what) { if (what == "visit") _island.Pet.Visit(); else Save(s => s with { Pet = what == "none" ? "" : what }); return "ok"; }
}
