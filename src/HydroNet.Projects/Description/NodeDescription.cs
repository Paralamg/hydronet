namespace HydroNet.Projects.Description;

/// <summary>Узел сети.</summary>
/// <param name="Id">Номер больше нуля, уникальный среди узлов.</param>
/// <param name="Type">Вид узла. Каждый режим задаёт значения всем подачам и отборам.</param>
/// <param name="Name">Имя для отчётов и сообщений или <see langword="null"/>.</param>
public sealed record NodeDescription(long Id, NodeType Type = NodeType.Junction, string? Name = null);
