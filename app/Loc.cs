using System.Globalization;

namespace SoundMixer;

public static partial class Loc
{
    public static string Lang { get; private set; } = Detect();

    public static bool IsEnglish => Lang == "en";

    private static string Detect() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "ru" or "uk" or "be" or "kk" ? "ru" : "en";

    public static void Init(string? lang) => Lang = lang is "ru" or "en" ? lang : Detect();

    public static string T(string ru) => IsEnglish && En.TryGetValue(ru, out var en) ? en : ru;

    public static string F(string ru, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(ru), args);
}
