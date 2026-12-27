using System.Globalization;
using HydroNet.Calibration.Measurements;
using NUnit.Framework;

namespace HydroNet.Calibration.Tests.Measurements;

public class CsvMeasurementSourceTests
{
    private const string Header = "time;data_point;value;quality\n";

    private static readonly DateTime Start = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);

    private string _path = null!;

    [SetUp]
    public void CreateFile() => _path = Path.GetTempFileName();

    [TearDown]
    public void DeleteFile() => File.Delete(_path);

    [Test]
    public async Task ReadsTable()
    {
        var samples = await Read(Header + "2026-08-01T00:00:00Z;1;5630000;192\n2026-08-01T00:00:02.5Z;2;-0.694;0\n");
        Assert.That(samples, Is.EqualTo(new Sample[] { new(Start, 1, 5630000, "192"), new(Start.AddSeconds(2.5), 2, -0.694, "0") }));
        Assert.That(samples[0].Time.Kind, Is.EqualTo(DateTimeKind.Utc));
    }

    [TestCase("2026-08-01T03:00:00+03:00")]
    [TestCase("2026-07-31T18:30:00-05:30")]
    [TestCase("2026-08-01 00:00:00.000Z")]
    [TestCase("2026-08-01T00:00:00.0000000Z")]
    public async Task ConvertsOffsetToUtc(string time) =>
        Assert.That((await Read($"{Header}{time};1;1;\n")).Single().Time, Is.EqualTo(Start));

    [Test]
    public async Task QualityColumnIsOptional()
    {
        Assert.That((await Read("time;data_point;value\n2026-08-01T00:00:00Z;1;1\n")).Single().Quality, Is.Null);
        Assert.That((await Read(Header + "2026-08-01T00:00:00Z;1;1;\n")).Single().Quality, Is.Null);
    }

    [TestCase("ru-RU")]
    [TestCase("en-US")]
    public async Task ReadsDecimalCommaAndPoint(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            var samples = await Read(Header + "2026-08-01T00:00:00Z;1;0,694;\n2026-08-01T00:00:00Z;2;0.694;\n2026-08-01T00:00:00Z;3;6.94e-1;\n");
            Assert.That(samples.Select(sample => sample.Value), Is.All.EqualTo(0.694));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestCase("")]
    [TestCase("NaN")]
    [TestCase("nan")]
    public async Task ReadsMissingValues(string value) =>
        Assert.That((await Read($"{Header}2026-08-01T00:00:00Z;1;{value};192\n")).Single().Value, Is.NaN);

    [Test]
    public async Task ReadsExcelFile()
    {
        var samples = await Read("\uFEFFtime;data_point;value;quality\r\n2026-08-01T00:00:00Z;1;5;192\r\n2026-08-01T00:00:01Z;1;6;192\r\n\r\n");
        Assert.That(samples.Select(sample => (sample.Value, sample.Quality)), Is.EqualTo(new[] { (5.0, "192"), (6.0, "192") }));
    }

    [Test]
    public async Task ReadsRowsAcrossBufferBorders()
    {
        const int count = 20_000;
        var rows = Enumerable.Range(0, count).Select(i => $"{Start.AddSeconds(i):yyyy-MM-ddTHH:mm:ss}Z;{i + 1};{i};{i % 3}\n");
        var samples = await Read(Header + string.Concat(rows));
        Assert.That(samples, Is.EqualTo(Enumerable.Range(0, count).Select(i => new Sample(Start.AddSeconds(i), i + 1, i, $"{i % 3}"))));
    }

    [TestCase("2026-08-01T00:00:00;1;1;", TestName = "RejectsTimeWithoutOffset")]
    [TestCase("2026-13-01T00:00:00Z;1;1;", TestName = "RejectsUnknownMonth")]
    [TestCase("2026-02-30T00:00:00Z;1;1;", TestName = "RejectsUnknownDay")]
    [TestCase("2026-08-01T00:00:00Z;1;5a;", TestName = "RejectsLettersInNumber")]
    [TestCase("2026-08-01T00:00:00Z;1;1,234,5;", TestName = "RejectsTwoCommas")]
    [TestCase("2026-08-01T00:00:00Z;1;1e999;", TestName = "RejectsInfinity")]
    [TestCase("2026-08-01T00:00:00Z;PT-1;1;", TestName = "RejectsTextId")]
    [TestCase("2026-08-01T00:00:00Z;1;1;192;0", TestName = "RejectsExtraColumn")]
    [TestCase("2026-08-01T00:00:00Z;1", TestName = "RejectsTruncatedRow")]
    [TestCase("\n2026-08-01T00:00:00Z;1;1;", TestName = "RejectsEmptyRowInside")]
    public void RejectsBadRow(string row)
    {
        var error = Assert.ThrowsAsync<MeasurementException>(() => Read(Header + "2026-08-01T00:00:00Z;1;1;\n" + row))!;
        Assert.That(error.Line, Is.EqualTo(3));
        Assert.That(error.Message, Does.Contain(Path.GetFileName(_path) + ":3"));
    }

    [TestCase("")]
    [TestCase("2026-08-01T00:00:00Z;1;1;192\n")]
    [TestCase("time,data_point,value\n")]
    [TestCase("time;data_point;value;status\n")]
    public void RejectsHeader(string text) =>
        Assert.That(Assert.ThrowsAsync<MeasurementException>(() => Read(text))!.Line, Is.EqualTo(1));

    [Test]
    public async Task RejectsDescendingTime()
    {
        const string rows = Header + "2026-08-01T00:00:05Z;1;1;\n2026-08-01T00:00:05Z;2;1;\n";
        Assert.That(await Read(rows), Has.Count.EqualTo(2));
        Assert.That(Assert.ThrowsAsync<MeasurementException>(() => Read(rows + "2026-08-01T00:00:04Z;1;1;\n"))!.Line, Is.EqualTo(4));
    }

    [Test]
    public async Task FiltersPeriod()
    {
        // The row after the period is broken: reading must stop at the first row outside.
        const string text = Header + "2026-08-01T00:00:00Z;1;0;\n2026-08-01T00:00:01Z;1;1;\n2026-08-01T00:00:02Z;1;2;\n" +
                            "2026-08-01T00:00:03Z;1;3;\nbroken";
        Assert.That((await Read(text, Start.AddSeconds(1), Start.AddSeconds(3))).Select(sample => sample.Value), Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void ReportsMissingFile()
    {
        var source = new CsvMeasurementSource(_path + ".absent");
        var error = Assert.ThrowsAsync<MeasurementException>(async () => await source.ReadAsync(null, null, default).CountAsync())!;
        Assert.That(error.Line, Is.Null);
    }

    [Test]
    public void StopsOnCancellation()
    {
        File.WriteAllText(_path, Header + string.Concat(Enumerable.Repeat("2026-08-01T00:00:00Z;1;1;\n", 100_000)));
        using var cancellation = new CancellationTokenSource();
        var count = 0;
        Assert.That(async () =>
        {
            await foreach (var _ in new CsvMeasurementSource(_path).ReadAsync(null, null, cancellation.Token))
                if (++count == 10)
                    cancellation.Cancel();
        }, Throws.InstanceOf<OperationCanceledException>());
        Assert.That(count, Is.LessThan(100_000));
        using var free = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private async Task<List<Sample>> Read(string text, DateTime? from = null, DateTime? to = null)
    {
        await File.WriteAllTextAsync(_path, text);
        return await new CsvMeasurementSource(_path).ReadAsync(from, to, default).ToListAsync();
    }
}
