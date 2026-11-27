namespace Sillshot.Core;

public sealed class DwellTimer
{
    private readonly IClock _clock;
    private readonly TimeSpan _threshold;
    private DateTime? _enteredAt;
    private bool _fired;

    public DwellTimer(IClock clock, TimeSpan threshold)
    {
        _clock = clock;
        _threshold = threshold;
    }

    public void Enter()
    {
        _enteredAt = _clock.Now;
        _fired = false;
    }

    public void Leave()
    {
        _enteredAt = null;
        _fired = false;
    }

    public bool Tick()
    {
        if (_enteredAt is null || _fired) return false;
        if (_clock.Now - _enteredAt.Value < _threshold) return false;
        _fired = true;
        return true;
    }
}
