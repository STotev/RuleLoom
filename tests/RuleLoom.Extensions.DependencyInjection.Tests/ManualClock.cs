using System.Threading.Channels;

namespace RuleLoom.Extensions.DependencyInjection.Tests;

/// <summary>A clock stopped at <paramref name="utcNow"/> whose timers fire only when a test elapses them.</summary>
internal sealed class ManualClock(DateTimeOffset utcNow) : TimeProvider
{
    private readonly Channel<ManualTimer> _timers = Channel.CreateUnbounded<ManualTimer>();

    public override DateTimeOffset GetUtcNow() => utcNow;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(() => callback(state), dueTime);
        _timers.Writer.TryWrite(timer);
        return timer;
    }

    public bool HasTimer => _timers.Reader.TryPeek(out _);

    /// <summary>The next timer the code under test starts. The timeout only keeps a broken test from hanging.</summary>
    public Task<ManualTimer> NextTimerAsync() => _timers.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask()
        .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

    internal sealed class ManualTimer(Action elapse, TimeSpan dueTime) : ITimer
    {
        public TimeSpan DueTime => dueTime;

        public void Elapse() => elapse();
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
