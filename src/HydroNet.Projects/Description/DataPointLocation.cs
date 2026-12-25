namespace HydroNet.Projects.Description;

/// <summary>Место точки данных.</summary>
public abstract record DataPointLocation
{
    private DataPointLocation()
    {
    }

    /// <summary>Точка в узле.</summary>
    /// <param name="Node">Номер узла.</param>
    public sealed record AtNode(long Node) : DataPointLocation;

    /// <summary>Точка на трубе или оборудовании.</summary>
    /// <param name="Arc">Номер трубы или оборудования.</param>
    public sealed record OnArc(long Arc) : DataPointLocation;
}
