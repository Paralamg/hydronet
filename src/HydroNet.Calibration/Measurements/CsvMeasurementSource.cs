using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Diagnostics;

namespace HydroNet.Calibration.Measurements;

/// <summary>Архив в одной таблице CSV со столбцами <c>time;data_point;value;quality</c>.</summary>
/// <remarks>
/// Разделитель — точка с запятой, значения в СИ, время со смещением (<see cref="UtcTime"/>). Столбец <c>quality</c>
/// необязателен. Дробная часть отделяется точкой или запятой, пустое значение и <c>NaN</c> означают отсутствие измерения.
/// Строки идут по неубыванию времени. Файл читается последовательно и в память целиком не загружается.
/// </remarks>
public sealed class CsvMeasurementSource : IMeasurementSource
{
    private const int BufferLength = 1 << 16, MaxLineLength = 1 << 20;
    private const string Columns = "time;data_point;value", QualityColumns = Columns + ";quality";

    private readonly string _path;

    /// <summary>Создаёт источник. Файл открывается при чтении.</summary>
    /// <param name="path">Путь к файлу.</param>
    public CsvMeasurementSource(string path)
    {
        Guard.IsNotNullOrWhiteSpace(path);
        _path = path;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> Warnings { get; private set; } = [];

    /// <inheritdoc/>
    /// <exception cref="MeasurementException">Файл не читается, строка записана неверно или время убывает.</exception>
    public async IAsyncEnumerable<Sample> ReadAsync(DateTime? from, DateTime? to, [EnumeratorCancellation] CancellationToken token)
    {
        Warnings = [];
        using var reader = Open();
        var parser = new Parser(Path.GetFileName(_path));
        var buffer = new char[BufferLength];
        var (start, end) = (0, 0);
        var hasUnfinishedLine = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = await FillAsync(reader, buffer.AsMemory(end), token).ConfigureAwait(false);
            end += count;
            while (true)
            {
                var length = buffer.AsSpan(start, end - start).IndexOf('\n');
                var isLast = length < 0 && count == 0;
                if (length < 0 && !(isLast && end > start))
                    break;
                var line = buffer.AsMemory(start, isLast ? end - start : length);
                start = isLast ? end : start + length + 1;
                hasUnfinishedLine = isLast;
                if (!parser.TryParse(line.Span, out var sample) || sample.Time < from)
                    continue;
                if (sample.Time >= to)
                    yield break;
                yield return sample;
            }

            if (count == 0)
                break;
            buffer.AsSpan(start, end - start).CopyTo(buffer);
            (start, end) = (0, end - start);
            if (end < buffer.Length)
                continue;
            if (end >= MaxLineLength)
                throw parser.Error("строка слишком длинная", 1);
            Array.Resize(ref buffer, buffer.Length * 2);
        }

        parser.Complete();
        // A cut number is still a number, so that only the missing line break can tell.
        if (hasUnfinishedLine)
            Warnings = [parser.Describe("последняя строка не завершена переводом строки, файл может быть обрезан")];
    }

    private StreamReader Open()
    {
        try
        {
            return new StreamReader(new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, BufferLength,
                FileOptions.SequentialScan));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new MeasurementException($"Файл измерений «{_path}» не читается: {error.Message}", inner: error);
        }
    }

    private async ValueTask<int> FillAsync(StreamReader reader, Memory<char> target, CancellationToken token)
    {
        try
        {
            return await reader.ReadAsync(target, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new MeasurementException($"Файл измерений «{_path}» не читается: {error.Message}", inner: error);
        }
    }

    private sealed class Parser(string file)
    {
        private readonly HashSet<string> _codes = [];
        private readonly char[] _number = new char[64];
        private string? _code;
        private DateTime _time;
        private long _line, _emptyLine;
        private bool _hasQuality;

        /// <summary>Parses one line. Returns false for the header and for empty lines, which only may end the file.</summary>
        public bool TryParse(ReadOnlySpan<char> text, out Sample sample)
        {
            sample = default;
            _line++;
            if (text is [.., '\r'])
                text = text[..^1];
            if (_line == 1)
            {
                _hasQuality = text is QualityColumns;
                return _hasQuality || text is Columns
                    ? false
                    : throw Error($"требуется заголовок {QualityColumns} или {Columns}");
            }

            if (text.IsEmpty)
            {
                if (_emptyLine == 0)
                    _emptyLine = _line;
                return false;
            }

            if (_emptyLine > 0)
            {
                _line = _emptyLine;
                throw Error("пустая строка внутри таблицы");
            }

            Span<Range> fields = stackalloc Range[5];
            var count = text.Split(fields, ';');
            if (count != (_hasQuality ? 4 : 3))
                throw Error($"требуется столбцов: {(_hasQuality ? 4 : 3)}");
            if (!UtcTime.TryParse(text[fields[0]], out var time))
                throw Error($"время «{Short(text[fields[0]])}» записано неверно; пример: 2026-08-01T00:00:00Z или 2026-08-01T03:00:00+03:00");
            if (time < _time)
                throw Error("время меньше, чем в предыдущей строке; отсортируйте таблицу по времени");
            if (!long.TryParse(text[fields[1]], NumberStyles.None, CultureInfo.InvariantCulture, out var point))
                throw Error($"номер точки данных «{Short(text[fields[1]])}» — не целое число");
            _time = time;
            sample = new Sample(time, point, Number(text[fields[2]]), _hasQuality ? Code(text[fields[3]]) : null);
            return true;
        }

        public void Complete()
        {
            if (_line > 0)
                return;
            _line = 1;
            throw Error("файл пуст");
        }

        public MeasurementException Error(string message, int offset = 0) =>
            new(Describe(message, offset), _line + offset);

        public string Describe(string message, int offset = 0) => $"{file}:{_line + offset}: {message}";

        private double Number(ReadOnlySpan<char> text)
        {
            if (text.IsEmpty)
                return double.NaN;
            if (text.Contains(',') && text.Length <= _number.Length)
            {
                text.Replace(_number, ',', '.');
                text = _number.AsSpan(0, text.Length);
            }

            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && !double.IsInfinity(value)
                ? value
                : throw Error($"значение «{Short(text)}» — не число");
        }

        // Equal codes share one string: an archive repeats a few of them in every row.
        private string? Code(ReadOnlySpan<char> text)
        {
            if (text.IsEmpty)
                return null;
            if (_code is not null && text.SequenceEqual(_code))
                return _code;
            var codes = _codes.GetAlternateLookup<ReadOnlySpan<char>>();
            if (!codes.TryGetValue(text, out _code))
                _codes.Add(_code = text.ToString());
            return _code;
        }

        private static string Short(ReadOnlySpan<char> text) => text.Length <= 40 ? text.ToString() : $"{text[..40]}…";
    }
}
