using System.Text.RegularExpressions;

namespace MDaktari.Api.Accounts;

internal static partial class ContactPhone
{
    public const string InvalidMessage = "Enter a valid phone number, such as 0712 345 678 or +254 712 345 678.";

    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 40) return null;
        var number = Separators().Replace(value.Trim(), "");
        if (KenyanLocal().IsMatch(number)) number = "+254" + number[1..];
        else if (KenyanCountryCode().IsMatch(number)) number = "+" + number;
        return International().IsMatch(number) ? number : null;
    }

    [GeneratedRegex(@"[\s().-]")]
    private static partial Regex Separators();
    [GeneratedRegex(@"\A0[1-9][0-9]{8}\z")]
    private static partial Regex KenyanLocal();
    [GeneratedRegex(@"\A254[1-9][0-9]{8}\z")]
    private static partial Regex KenyanCountryCode();
    [GeneratedRegex(@"\A\+[1-9][0-9]{7,14}\z")]
    private static partial Regex International();
}
