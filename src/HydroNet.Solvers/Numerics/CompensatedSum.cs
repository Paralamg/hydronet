namespace HydroNet.Solvers.Numerics;

/// <summary>Компенсированная сумма Ноймайера для вкладов разного знака и масштаба.</summary>
internal struct CompensatedSum
{
    private double _sum;
    private double _correction;

    public readonly double Value => _sum + _correction;

    public void Add(double value)
    {
        double next = _sum + value;
        _correction += Math.Abs(_sum) >= Math.Abs(value)
            ? (_sum - next) + value
            : (value - next) + _sum;
        _sum = next;
    }
}
