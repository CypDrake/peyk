using System.Globalization;

namespace Peyk;

/// <summary>
/// Arayüz dili: Türkçe ya da İngilizce. Her yazı iki dilde, kullanıldığı yerde yan yana durur:
/// <c>Lang.T("Türkçesi", "English")</c>. Ayrı kaynak dosyası yoktur; bir yazıyı değiştiren iki dilini birlikte görür.
/// Dil açılışta bir kez belirlenir. Pencereler yazılarını oluşturulurken aldığı için değişiklik yeniden açılınca geçerli olur.
/// </summary>
static class Lang
{
    /// <summary>Seçim yapılmadıysa: Windows'un görüntüleme dili Türkçe ise Türkçe, değilse İngilizce.</summary>
    public static bool English { get; private set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "tr";

    /// <summary>İki harfli dil kodu: "tr" ya da "en".</summary>
    public static string Code => English ? "en" : "tr";

    /// <param name="choice">"tr" ya da "en"; başka bir değer (ya da null) mevcut seçimi değiştirmez.</param>
    public static void Set(string? choice)
    {
        switch (choice?.Trim().ToLowerInvariant())
        {
            case "tr": English = false; break;
            case "en": English = true; break;
        }
    }

    public static string T(string turkish, string english) => English ? english : turkish;
}
