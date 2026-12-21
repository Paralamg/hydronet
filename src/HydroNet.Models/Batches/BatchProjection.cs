using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models.Batches;

internal sealed class BatchProjection
{
    private readonly double[] _coordinates;
    private readonly double _area;
    private readonly double[] _hydraulicMass;

    public BatchProjection(double[] coordinates, double area)
    {
        Guard.IsNotNull(coordinates);
        Guard.IsTrue(coordinates.Length >= 2 && coordinates[0] == 0, nameof(coordinates));
        Guard.IsTrue(double.IsFinite(area) && area > 0, nameof(area));

        for (var point = 1; point < coordinates.Length; point++)
            Guard.IsTrue(double.IsFinite(coordinates[point]) && coordinates[point] > coordinates[point - 1],
                nameof(coordinates));

        _coordinates = (double[])coordinates.Clone();
        _area = area;
        _hydraulicMass = new double[coordinates.Length];
        Cells = new WaveFluid[coordinates.Length - 1];
    }

    public WaveFluid[] Cells { get; }

    public BatchProjection Copy()
    {
        var copy = new BatchProjection(_coordinates, _area);
        _hydraulicMass.CopyTo(copy._hydraulicMass, 0);
        Cells.CopyTo(copy.Cells, 0);
        return copy;
    }

    public void Update(ReadOnlySpan<double> densities, BatchQueue queue, IFluidPropertiesModel model)
    {
        Guard.IsNotNull(queue);
        Guard.IsNotNull(model);
        Guard.IsTrue(densities.Length == Cells.Length, nameof(densities));
        var queueMass = queue.Mass;
        Guard.IsTrue(double.IsFinite(queueMass) && queueMass > 0, nameof(queue));

        for (var cell = 0; cell < densities.Length; cell++)
        {
            var volume = _area * (_coordinates[cell + 1] - _coordinates[cell]);
            var mass = volume * densities[cell];
            var endMass = _hydraulicMass[cell] + mass;
            Guard.IsTrue(double.IsFinite(endMass) && endMass > _hydraulicMass[cell], nameof(densities));
            _hydraulicMass[cell + 1] = endMass;
        }

        var batches = queue.Items;
        var batchIndex = 0;
        var batchMass = new BatchMixing.Sum();
        batchMass.Add(batches[0].Mass);
        var remaining = new BatchMixing.Sum();
        remaining.Add(batches[0].Mass);
        var position = 0d;
        var parts = new List<WaveBatch>();

        // Границы сравниваем в общей массовой координате, но остаток партии считаем отдельно:
        // прибавление малой партии к префиксу может не изменить его значения.
        for (var cell = 0; cell < Cells.Length; cell++)
        {
            var cellEnd = QueueMassAtPoint(cell + 1, queueMass);
            Guard.IsTrue(cellEnd > position, nameof(queue));
            bool lastCell = cell == Cells.Length - 1;

            while (batchIndex < batches.Count && (lastCell || position < cellEnd))
            {
                var batch = batches[batchIndex];
                var batchEnd = Math.Min(batchMass.Value, queueMass);
                if (!lastCell && batchEnd > cellEnd)
                {
                    var overlap = Math.Min(remaining.Value, cellEnd - position);
                    if (overlap > 0)
                    {
                        parts.Add(new WaveBatch(batch.Fluid, overlap));
                        remaining.Add(-overlap);
                    }

                    position = cellEnd;
                    break;
                }

                if (remaining.Value > 0)
                    parts.Add(new WaveBatch(batch.Fluid, remaining.Value));

                position = Math.Max(position, batchEnd);
                batchIndex++;
                if (batchIndex < batches.Count)
                {
                    remaining = default;
                    remaining.Add(batches[batchIndex].Mass);
                    batchMass.Add(batches[batchIndex].Mass);
                }
            }

            Cells[cell] = BatchMixing.Blend(model, parts, byEnthalpy: true);
            parts.Clear();
        }
    }

    /// <summary>Возвращает гидравлический запас от начала трубы до координаты <paramref name="x"/> в кг.</summary>
    public double MassAt(double x)
    {
        Guard.IsTrue(x >= 0 && x <= _coordinates[^1], nameof(x));
        Guard.IsTrue(_hydraulicMass[^1] > 0, nameof(_hydraulicMass));

        var point = Array.BinarySearch(_coordinates, x);
        if (point >= 0)
            return _hydraulicMass[point];

        var end = ~point;
        var start = end - 1;
        var fraction = (x - _coordinates[start]) / (_coordinates[end] - _coordinates[start]);
        return _hydraulicMass[start] + fraction * (_hydraulicMass[end] - _hydraulicMass[start]);
    }

    public WaveBatchProfile Snapshot(BatchQueue queue)
    {
        Guard.IsNotNull(queue);
        var queueMass = queue.Mass;
        Guard.IsTrue(double.IsFinite(queueMass) && queueMass > 0, nameof(queue));
        var hydraulicMass = _hydraulicMass[^1];
        Guard.IsTrue(hydraulicMass > 0, nameof(hydraulicMass));

        var batches = queue.Items;
        var positions = new WaveBatchPosition[batches.Count];
        var cell = 0;
        var cellStart = 0d;
        var cellEnd = QueueMassAtPoint(1, queueMass);
        var boundary = 0d;
        var batchMass = new BatchMixing.Sum();

        for (var i = 0; i < batches.Count - 1; i++)
        {
            var batch = batches[i];
            batchMass.Add(batch.Mass);
            var batchEnd = Math.Min(batchMass.Value, queueMass);
            while (cell + 1 < Cells.Length && batchEnd > cellEnd)
            {
                cell++;
                cellStart = cellEnd;
                cellEnd = QueueMassAtPoint(cell + 1, queueMass);
            }

            var fraction = batchEnd == cellEnd ? 1 : (batchEnd - cellStart) / (cellEnd - cellStart);
            var end = fraction == 1
                ? _coordinates[cell + 1]
                : _coordinates[cell] + fraction * (_coordinates[cell + 1] - _coordinates[cell]);
            positions[i] = new WaveBatchPosition(batch, boundary, end);
            boundary = end;
        }

        positions[^1] = new WaveBatchPosition(batches[^1], boundary, _coordinates[^1]);
        var error = Math.Abs(queueMass - hydraulicMass) / hydraulicMass;
        return new WaveBatchProfile(Array.AsReadOnly(positions), hydraulicMass, error);
    }

    private double QueueMassAtPoint(int point, double queueMass) =>
        _hydraulicMass[point] / _hydraulicMass[^1] * queueMass;
}
