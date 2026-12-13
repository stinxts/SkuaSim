using System.Text.RegularExpressions;

internal static class TestText
{
    /// <summary>The digits of a save time can contain any short number, so times are cut before looking for one.</summary>
    public static string WithoutTimes(string json) => Regex.Replace(json, @"\d{4}-\d\d-\d\dT[\d:.]+Z?", "<time>");
}
