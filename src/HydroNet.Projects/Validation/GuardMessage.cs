using System.Text.RegularExpressions;

namespace HydroNet.Projects.Validation;

/// <summary>Extracts the Russian text that Guard and ArgumentException wrap into an English sentence.</summary>
internal static partial class GuardMessage
{
    public static string Clean(string message)
    {
        if (Wrapped().Match(message) is { Success: true } wrapped)
            return wrapped.Groups["text"].Value;
        return Bare().IsMatch(message) ? "недопустимое значение" : Suffix().Replace(message, "");
    }

    [GeneratedRegex("""^Parameter "[^"]*" .*?: "(?<text>.+?)"\.""", RegexOptions.Singleline)]
    private static partial Regex Wrapped();

    [GeneratedRegex("""^Parameter "[^"]*" """)]
    private static partial Regex Bare();

    [GeneratedRegex(@" \(Parameter '[^']*'\)")]
    private static partial Regex Suffix();
}
