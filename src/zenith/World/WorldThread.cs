namespace Zenith.World;

/// <summary>
/// Marks the thread that is running a game-loop tick (ADR §183). On that thread the world never loads or generates a column: a column
/// that is not resident is the edge of what is known. Anywhere else (world setup, tests, async streaming) a missing column is loaded
/// on demand as before.
/// </summary>
static class WorldThread
{
    [ThreadStatic] private static int _gameLoopDepth;

    private static volatile bool _loopRunning;

    /// <summary>True while the current thread is inside a game-loop tick.</summary>
    public static bool IsGameLoop => _gameLoopDepth > 0;

    /// <summary>True while a real game loop thread is running (not tests that tick systems directly).</summary>
    public static bool LoopRunning { get => _loopRunning; set => _loopRunning = value; }

    /// <summary>
    /// Debug builds: state owned by the loop is touched from another thread while a loop is running. Release builds compile this out;
    /// the source test on the session handlers is the guard that always runs (ADR §183).
    /// </summary>
    [System.Diagnostics.Conditional("DEBUG")]
    public static void AssertOwnedByLoop(string what) =>
        System.Diagnostics.Debug.Assert(!LoopRunning || IsGameLoop, $"{what} is owned by the game loop (ADR §183).");

    /// <summary>Marks the current thread as running a tick until the returned scope is disposed.</summary>
    public static Scope EnterGameLoop()
    {
        _gameLoopDepth++;
        return new Scope();
    }

    public readonly struct Scope : IDisposable
    {
        public void Dispose() => _gameLoopDepth--;
    }
}
