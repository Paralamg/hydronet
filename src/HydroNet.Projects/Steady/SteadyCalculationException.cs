namespace HydroNet.Projects.Steady;

/// <summary>Стационарный расчёт не выполнен. Сообщение называет объекты описания по именам.</summary>
public sealed class SteadyCalculationException : Exception
{
    /// <summary>Создаёт исключение с причиной отказа.</summary>
    /// <param name="message">Причина на русском.</param>
    /// <param name="innerException">Исключение решателя или <see langword="null"/>.</param>
    public SteadyCalculationException(string message, Exception? innerException = null) : base(message, innerException)
    {
    }
}
