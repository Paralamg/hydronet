namespace HydroNet.Projects.Description;

/// <summary>Место установки датчика.</summary>
public abstract record SensorLocation
{
    private SensorLocation()
    {
    }

    /// <summary>Датчик в узле.</summary>
    /// <param name="Node">Имя узла.</param>
    public sealed record AtNode(string Node) : SensorLocation;

    /// <summary>Датчик на трубе.</summary>
    /// <param name="Pipe">Имя трубы.</param>
    /// <param name="Position">Положение на трассе по шкале <see cref="PipeDescription.Profile"/>, м.</param>
    public sealed record OnPipe(string Pipe, double Position) : SensorLocation;
}
