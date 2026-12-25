namespace HydroNet.Projects.Description;

/// <summary>Вид узла. Он постоянен, значения на границе задаёт режим.</summary>
public enum NodeType
{
    /// <summary>Внутренний узел без внешнего расхода.</summary>
    Junction,

    /// <summary>Подача нефти в сеть.</summary>
    Supply,

    /// <summary>Отбор нефти из сети.</summary>
    Offtake
}
