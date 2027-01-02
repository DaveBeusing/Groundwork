namespace Groundwork.Rendering;

/// <summary>The surface of one drawn ground. It forms in the background, so neither the terrain nor a frame waits for it.</summary>
/// <remarks>Cells lie on the canonical grid of the planet. Until the new ones are ready, those of the ground before therefore stay right
/// for everything that did not change, also with another origin.</remarks>
internal sealed class BouncedLightSource
{
    private readonly Task<BouncedLightSurface?> _build;
    private BouncedLightSurface? _before;

    internal BouncedLightSource(BouncedLightSurface? surface) => _build = Task.FromResult(surface);

    /// <param name="create">Reads only immutable meshes. Null means that this ground has no surface.</param>
    /// <param name="previous">The ground drawn before on the same planet.</param>
    internal BouncedLightSource(Func<BouncedLightSurface?> create, BouncedLightSource? previous)
    {
        _before = previous?.Read();
        _build = Task.Run(() =>
        {
            try
            {
                return create();
            }
            catch (Exception error) when (error is ArgumentException or ArithmeticException or OutOfMemoryException)
            {
                // The frame keeps its even light.
                return null;
            }
        });
    }

    internal Task Ready => _build;

    /// <summary>The newest surface that is ready. Null without one.</summary>
    internal BouncedLightSurface? Read()
    {
        // Another thread can take the reference away only after the work has ended.
        var before = Volatile.Read(ref _before);
        if (!_build.IsCompleted)
            return before;
        Volatile.Write(ref _before, null);
        return _build.IsCompletedSuccessfully ? _build.Result : null;
    }
}
