using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Lists;

public static class TextFold
{
    public const string From = "İIıŞşĞğÇçÖöÜü";
    public const string To = "iiissggccoouu";

    public static string Fold(string text) => Translate(text, From, To)!.ToLowerInvariant();

    public static string? Translate(string? text, string from, string to) =>
        text is null ? null : string.Create(text.Length, (text, from, to), static (span, state) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                var index = state.from.IndexOf(state.text[i]);
                span[i] = index < 0 ? state.text[i] : state.to[index];
            }
        });

    public static string? RegexpReplace(string? text, string pattern, string replacement, string flags) =>
        text is null ? null : Regex.Replace(text, pattern, replacement);

    public static void RegisterWith(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDbFunction(typeof(TextFold).GetMethod(nameof(Translate))!).HasName("translate").IsBuiltIn();
        modelBuilder.HasDbFunction(typeof(TextFold).GetMethod(nameof(RegexpReplace))!).HasName("regexp_replace").IsBuiltIn();
    }
}
