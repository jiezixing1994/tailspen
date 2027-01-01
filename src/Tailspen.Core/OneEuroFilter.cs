namespace Tailspen.Core;

/// <summary>
/// Steadies a hand-held mouse. Slow movement is smoothed strongly (that is where wobble shows),
/// fast movement lightly (that is where lag shows). See https://gery.casiez.net/1euro/.
/// </summary>
/// <remarks>
/// Trailing distance never exceeds about 1 / (2 * pi * Beta) pixels, however fast the mouse moves.
/// The defaults keep it near 4 pixels.
/// </remarks>
public sealed class OneEuroFilter(double minCutoffHz = 3.0, double beta = 0.04)
{
    private const double SpeedCutoffHz = 1.0;

    private InkPoint _value;
    private double _speedX, _speedY;
    private TimeSpan _last;
    private bool _started;

    public InkPoint Next(InkPoint raw, TimeSpan now)
    {
        if (!_started)
        {
            _started = true;
            _value = raw;
            _last = now;
            return raw;
        }

        // Several mouse events can share a timestamp; a zero interval would divide by zero.
        double dt = Math.Max((now - _last).TotalSeconds, 0.001);
        _last = now;

        double a = Alpha(SpeedCutoffHz, dt);
        _speedX += a * ((raw.X - _value.X) / dt - _speedX);
        _speedY += a * ((raw.Y - _value.Y) / dt - _speedY);

        // One cutoff for both axes, so a diagonal is not bent toward its faster axis.
        double speed = Math.Sqrt(_speedX * _speedX + _speedY * _speedY);
        double b = Alpha(minCutoffHz + beta * speed, dt);
        _value = new InkPoint(_value.X + b * (raw.X - _value.X), _value.Y + b * (raw.Y - _value.Y));
        return _value;
    }

    private static double Alpha(double cutoffHz, double dt) => 1.0 / (1.0 + 1.0 / (2 * Math.PI * cutoffHz * dt));
}
