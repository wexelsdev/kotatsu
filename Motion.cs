// Everything that moves is a spring: it can be sent somewhere else at any moment and carries its speed along, so
// interrupting an animation never makes it jump. Steps are measured in time, not in frames: on a slow machine
// there are fewer frames, not a slower desktop.
using Nekotia;
using Nekotia.Gui;

namespace Kotatsu;

public struct Spring
{
    public double V;       // where it is
    public double Speed;   // per second
    public double To;      // where it is going
}

/// A rectangle whose sides move.
public struct SpringRect
{
    public Spring X, Y, R, B;   // left, top, right, bottom
}

public static unsafe class Motion
{
    // One physics for the whole desktop: quick, with a barely visible overshoot.
    const double Omega = 24, Damping = 0.88;
    const double StepSeconds = 0.004;

    public static bool Enabled = true;

    public static void Jump(Spring* s, double to)
    {
        s->V = s->To = to;
        s->Speed = 0;
    }

    public static void Go(Spring* s, double to)
    {
        if (Enabled)
            s->To = to;
        else
            Jump(s, to);
    }

    /// Advances by `seconds`; `rest` is how close counts as arrived. True while it is still moving.
    public static bool Step(Spring* s, double seconds, double rest)
    {
        if (s->V == s->To && s->Speed == 0)
            return false;
        for (double left = seconds; left > 0; left -= StepSeconds) {
            double dt = left < StepSeconds ? left : StepSeconds;
            s->Speed += (Omega * Omega * (s->To - s->V) - 2 * Damping * Omega * s->Speed) * dt;
            s->V += s->Speed * dt;
        }
        if (Maths.Abs(s->To - s->V) < rest && Maths.Abs(s->Speed) < rest * 20) {
            s->V = s->To;
            s->Speed = 0;
        }
        return true;
    }

    public static void Jump(SpringRect* s, Rect r)
    {
        Jump(&s->X, r.X);
        Jump(&s->Y, r.Y);
        Jump(&s->R, r.Right);
        Jump(&s->B, r.Bottom);
    }

    public static void Go(SpringRect* s, Rect r)
    {
        Go(&s->X, r.X);
        Go(&s->Y, r.Y);
        Go(&s->R, r.Right);
        Go(&s->B, r.Bottom);
    }

    public static bool Step(SpringRect* s, double seconds)
    {
        bool x = Step(&s->X, seconds, 0.4), y = Step(&s->Y, seconds, 0.4);
        bool r = Step(&s->R, seconds, 0.4), b = Step(&s->B, seconds, 0.4);
        return x || y || r || b;
    }

    public static Rect Now(SpringRect* s)
    {
        int x = Round(s->X.V), y = Round(s->Y.V);
        return new Rect(x, y, Round(s->R.V) - x, Round(s->B.V) - y);
    }

    public static int Round(double v) => (int)Maths.Floor(v + 0.5);

    /// A 0…1 spring as an opacity.
    public static uint Alpha(double v) => v <= 0 ? 0u : v >= 1 ? 255u : (uint)(v * 255);
}
