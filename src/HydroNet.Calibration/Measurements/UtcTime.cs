using System.Globalization;

namespace HydroNet.Calibration.Measurements;

/// <summary>Время с явным смещением от UTC.</summary>
public static class UtcTime
{
    /// <summary>
    /// Разбирает время вида <c>2026-08-01T03:00:00+03:00</c> или <c>2026-08-01T00:00:00.5Z</c>. Вместо <c>T</c> допустим пробел,
    /// долей секунды не больше семи знаков.
    /// </summary>
    /// <param name="text">Текст.</param>
    /// <param name="time">Время UTC.</param>
    /// <returns><see langword="false"/>, если текст записан иначе или смещение не указано.</returns>
    public static bool TryParse(ReadOnlySpan<char> text, out DateTime time)
    {
        // DateTimeOffset.ParseExact would do the same several times slower, which matters for archives of 10^8 rows.
        time = default;
        if (text.Length < 20 || text[4] != '-' || text[7] != '-' || text[10] is not ('T' or ' ') || text[13] != ':' || text[16] != ':' ||
            !Digits(text[..4], out var year) || !Digits(text[5..7], out var month) || !Digits(text[8..10], out var day) ||
            !Digits(text[11..13], out var hour) || !Digits(text[14..16], out var minute) || !Digits(text[17..19], out var second) ||
            year == 0 || month is 0 or > 12 || day == 0 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59)
            return false;

        var rest = text[19..];
        var ticks = 0L;
        if (rest[0] == '.')
        {
            var length = 1;
            while (length < rest.Length && char.IsAsciiDigit(rest[length]))
                length++;
            if (length is 1 or > 8 || !Digits(rest[1..length], out var fraction))
                return false;
            ticks = fraction;
            for (var i = length; i < 8; i++)
                ticks *= 10;
            rest = rest[length..];
        }

        if (rest is not "Z")
        {
            if (rest.Length != 6 || rest[0] is not ('+' or '-') || rest[3] != ':' || !Digits(rest[1..3], out var hours) ||
                !Digits(rest[4..6], out var minutes) || hours > 14 || minutes > 59)
                return false;
            var offset = (hours * 60 + minutes) * TimeSpan.TicksPerMinute;
            ticks += rest[0] == '+' ? -offset : offset;
        }

        ticks += new DateTime(year, month, day, hour, minute, second).Ticks;
        if (ticks < 0 || ticks > DateTime.MaxValue.Ticks)
            return false;
        time = new DateTime(ticks, DateTimeKind.Utc);
        return true;
    }

    private static bool Digits(ReadOnlySpan<char> text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
