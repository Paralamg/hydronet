using System.Globalization;
using HydroNet.Projects.Units;
using NUnit.Framework;

namespace HydroNet.Projects.Tests.Units;

public class UnitParserTests
{
    [TestCase("6,3 МПа", Dimension.Pressure, 6.3e6)]
    [TestCase("6.3 МПа", Dimension.Pressure, 6.3e6)]
    [TestCase("6.3МПа", Dimension.Pressure, 6.3e6)]
    [TestCase("6.3e3 кПа", Dimension.Pressure, 6.3e6)]
    [TestCase("1 кгс/см²", Dimension.Pressure, 98066.5)]
    [TestCase("1 кгс/см2", Dimension.Pressure, 98066.5)]
    [TestCase("1 бар", Dimension.Pressure, 1e5)]
    [TestCase("1000 мм", Dimension.Length, 1.0)]
    [TestCase("87.4 км", Dimension.Length, 87400)]
    [TestCase("3600 м³/ч", Dimension.VolumeFlowRate, 1.0)]
    [TestCase("3600 м3/ч", Dimension.VolumeFlowRate, 1.0)]
    [TestCase("3.6 т/ч", Dimension.MassFlowRate, 1.0)]
    [TestCase("3600 кг/ч", Dimension.MassFlowRate, 1.0)]
    [TestCase("20 °C", Dimension.Temperature, 293.15)]
    [TestCase("-10 °С", Dimension.Temperature, 263.15)] // Cyrillic С
    [TestCase("293.15 К", Dimension.Temperature, 293.15)]
    [TestCase("12 сСт", Dimension.KinematicViscosity, 1.2e-5)]
    [TestCase("12 мм²/с", Dimension.KinematicViscosity, 1.2e-5)]
    [TestCase("850 кг/м3", Dimension.Density, 850)]
    [TestCase("2 кДж/(кг·К)", Dimension.HeatCapacity, 2000)]
    [TestCase("2000 Дж/(кг·K)", Dimension.HeatCapacity, 2000)] // Latin K
    [TestCase("0.5 %", Dimension.Fraction, 0.005)]
    [TestCase("0.5 доля", Dimension.Fraction, 0.5)]
    public void ConvertsToSi(string text, Dimension dimension, double expected)
    {
        Assert.That(UnitParser.TryParse(text, dimension, out var value, out var error), Is.True, error);
        Assert.That(value, Is.EqualTo(expected).Within(1e-9).Percent);
        Assert.That(error, Is.Null);
    }

    [TestCase("6.3", "единица")]            // unit is mandatory
    [TestCase("6.3 м", "давлен")]           // wrong dimension
    [TestCase("1.000,5 МПа", "число")]      // ambiguous separators
    [TestCase("1 000 МПа", "число")]        // digit grouping
    [TestCase("NaN МПа", "число")]
    [TestCase("1e999 МПа", "число")]
    [TestCase("", "число")]
    [TestCase("6.3 мПа", "мПа")]            // milli is not mega
    public void RejectsWithReason(string text, string fragment)
    {
        Assert.That(UnitParser.TryParse(text, Dimension.Pressure, out _, out var error), Is.False);
        Assert.That(error, Does.Contain(fragment));
    }

    [TestCase("ru-RU")]
    [TestCase("en-US")]
    public void IgnoresSystemCulture(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            foreach (var text in new[] { "0.5 %", "0,5 %" })
            {
                Assert.That(UnitParser.TryParse(text, Dimension.Fraction, out var value, out _), Is.True);
                Assert.That(value, Is.EqualTo(0.005).Within(1e-15));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestCase("-4.0e-6", -4e-6)]
    [TestCase("+1,5", 1.5)]
    public void ParsesPlainNumbers(string text, double expected)
    {
        Assert.That(UnitParser.TryParseNumber(text, out var value), Is.True);
        Assert.That(value, Is.EqualTo(expected));
    }

    [TestCase("1,234,567")]
    [TestCase("0x10")]
    [TestCase(".")]
    [TestCase("∞")]
    public void RejectsMalformedNumbers(string text) =>
        Assert.That(UnitParser.TryParseNumber(text, out _), Is.False);

    [Test]
    public void GivesFactorAndOffset()
    {
        Assert.That(UnitParser.TryGetFactor("°C", Dimension.Temperature, out var factor, out var offset), Is.True);
        Assert.That((factor, offset), Is.EqualTo((1.0, 273.15)));
        Assert.That(UnitParser.TryGetFactor("МПа", Dimension.Length, out _, out _), Is.False);
    }
}
