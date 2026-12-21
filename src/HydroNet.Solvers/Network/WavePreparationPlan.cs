using System.Runtime.ExceptionServices;
using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;

namespace HydroNet.Solvers.Network;

/// <summary>Расписание подготовки соседних волновых труб на весь срок службы сеток.</summary>
internal sealed class WavePreparationPlan
{
    private readonly ITwoPortArc[] _ports;
    private readonly Group[] _groups;

    private WavePreparationPlan(ITwoPortArc[] ports, Group[] groups)
    {
        _ports = ports;
        _groups = groups;
    }

    internal int BoundaryCount => _groups.Sum(g => g.BoundaryCount);

    internal static WavePreparationPlan Build(ITwoPortArc[] ports, WaveGrid[] grids, int maxDegree,
        int minimumCells = 1536, bool splitLongPipes = true)
    {
        var degree = maxDegree == 0 ? Environment.ProcessorCount : maxDegree;
        if (degree == 1)
            return new(ports, []);

        var groups = new List<Group>();
        var grid = 0;
        var index = 0;
        while (index < ports.Length)
        {
            if (ports[index] is not WaveTwoPort { Wave: IRangedWaveArc })
            {
                if (ports[index++] is WaveTwoPort)
                    grid++;
                continue;
            }

            var first = index;
            var firstGrid = grid;
            long total = 0;
            while (index < ports.Length && ports[index] is WaveTwoPort { Wave: IRangedWaveArc })
            {
                total += grids[grid++].CharacteristicSegments;
                index++;
            }

            if (total < minimumCells || total < 2)
                continue;

            var target = 1 + (total - 1) / (2L * degree);
            var group = Group.Create(ports, first, grids.AsSpan(firstGrid, grid - firstGrid),
                target, degree, splitLongPipes);
            if (group is not null)
                groups.Add(group);
        }
        return new(ports, [.. groups]);
    }

    internal void BeginStep(double inner, CancellationToken token)
    {
        var index = 0;
        foreach (var group in _groups)
        {
            while (index < group.First)
                _ports[index++].BeginStep(inner);
            group.Prepare(token);
            index = group.End;
        }
        while (index < _ports.Length)
            _ports[index++].BeginStep(inner);
    }

    private readonly record struct Pipe(WaveTwoPort Port, IRangedWaveArc Wave, int RangeEnd);
    private readonly record struct CellRange(IRangedWaveArc Wave, int Start, int End);

    private sealed class Group(int first, Pipe[] pipes, CellRange[] ranges, int[] offsets, int degree)
    {
        public int First => first;
        public int End => first + pipes.Length;
        public int BoundaryCount => ranges.Count(r => r.Start > 0);

        public static Group? Create(ITwoPortArc[] ports, int first, ReadOnlySpan<WaveGrid> grids,
            long target, int degree, bool splitLongPipes)
        {
            var pipes = new Pipe[grids.Length];
            var ranges = new List<CellRange>();
            var offsets = new List<int> { 0 };
            long load = 0;
            for (var i = 0; i < grids.Length; i++)
            {
                var port = (WaveTwoPort)ports[first + i];
                var wave = (IRangedWaveArc)port.Wave;
                var cells = grids[i].CharacteristicSegments;
                var parts = splitLongPipes ? (cells + target - 1) / target : Math.Min(1, cells);
                var start = 0;
                for (long part = 1; part <= parts; part++)
                {
                    var end = (int)(cells * part / parts);
                    if (load > 0 && load + end - start > target)
                    {
                        offsets.Add(ranges.Count);
                        load = 0;
                    }
                    ranges.Add(new(wave, start, end));
                    load += end - start;
                    start = end;
                }
                pipes[i] = new(port, wave, ranges.Count);
            }
            if (offsets.Count == 1)
                return null;
            offsets.Add(ranges.Count);
            return new(first, pipes, [.. ranges], [.. offsets], Math.Min(degree, offsets.Count - 1));
        }

        private sealed record Failure(int Index, bool SourcesReady, ExceptionDispatchInfo Error);

        private readonly Failure?[] _failures = new Failure?[offsets.Length - 1];
        private int _rangeLimit;

        public void Prepare(CancellationToken token)
        {
            var count = 0;
            try
            {
                for (; count < pipes.Length; count++)
                    pipes[count].Wave.BeginPreparation();
            }
            catch
            {
                // Ошибка в предыдущей трубе имеет приоритет над отказом начала подготовки.
                PreparePrefix(count, token);
                throw;
            }
            PreparePrefix(count, token);
        }

        private void PreparePrefix(int count, CancellationToken token)
        {
            if (count == 0)
                return;

            _rangeLimit = pipes[count - 1].RangeEnd;
            var options = new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = token };
            Failure? failure;
            try
            {
                Parallel.For(0, _failures.Length, options, PrepareJob);
                token.ThrowIfCancellationRequested();
                // Задания идут в порядке диапазонов. Все диапазоны левее первого отказа готовы.
                failure = Array.Find(_failures, static item => item is not null);
            }
            finally
            {
                Array.Clear(_failures);
            }

            var index = 0;
            foreach (var pipe in pipes.AsSpan(0, count))
            {
                while (index < pipe.RangeEnd)
                {
                    var start = ranges[index].Start;
                    var failed = failure?.Index == index ? failure : null;
                    if (start > 0 && failed is not { SourcesReady: false })
                        pipe.Wave.PrepareBoundary(start);
                    failed?.Error.Throw();
                    index++;
                }
                pipe.Port.SetPreparedEnds(pipe.Wave.FinishPreparation());
            }
        }

        private void PrepareJob(int job)
        {
            var end = Math.Min(offsets[job + 1], _rangeLimit);
            for (var i = offsets[job]; i < end; i++)
            {
                var range = ranges[i];
                var sourcesReady = false;
                try
                {
                    range.Wave.PrepareRange(range.Start, range.End, out sourcesReady);
                }
                catch (Exception error)
                {
                    _failures[job] = new Failure(i, sourcesReady, ExceptionDispatchInfo.Capture(error));
                    return;
                }
            }
        }
    }
}
