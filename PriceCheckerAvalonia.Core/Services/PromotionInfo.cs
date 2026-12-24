using System.Globalization;
using System.Text.RegularExpressions;

namespace PriceCheckerAvalonia.Core.Services;

public class PromotionInfo
{
    public double Day { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public bool IsActive { get; set; }

    public static PromotionInfo Parse(string? memo)
    {
        var result = new PromotionInfo();

        if (string.IsNullOrWhiteSpace(memo))
            return result;

        if (memo.Contains("Card=", StringComparison.OrdinalIgnoreCase))
            return result;

        // Уцінка за терміном придатності має пріоритет над звичайною акцією
        var markdown = MarkdownRegex.Match(memo);
        if (markdown.Success)
        {
            var percent = GetMarkdownPercent(
                markdown.Groups[1].Value, markdown.Groups[2].Value.Split(','), DateTime.Now);
            result.Day = -percent;
            result.IsActive = percent > 0;
            return result;
        }

        // $Day=
        var dayStart = memo.IndexOf("$Day=", StringComparison.Ordinal);

        if (dayStart >= 0)
        {
            dayStart += 5;

            var dayEnd = memo.IndexOf(';', dayStart);

            if (dayEnd > dayStart &&
                double.TryParse(
                    memo[dayStart..dayEnd],
                    NumberStyles.Any,
                    CultureInfo.InvariantCulture,
                    out var day))
            {
                result.Day = day;
            }
        }

        // $DayPeriod=
        var periodStart = memo.IndexOf("$DayPeriod=", StringComparison.Ordinal);

        if (periodStart >= 0)
        {
            periodStart += "$DayPeriod=".Length;

            var periodEnd = memo.IndexOf(';', periodStart);

            if (periodEnd > periodStart)
            {
                var period = memo[periodStart..periodEnd];
                var parts = period.Split(',');

                if (parts.Length >= 2)
                {
                    if (DateTime.TryParseExact(
                        parts[0],
                        "dd-MM-yyyy",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var dateFrom))
                    {
                        result.DateFrom = dateFrom;
                    }

                    if (DateTime.TryParseExact(
                        parts[1],
                        "dd-MM-yyyy",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var dateTo))
                    {
                        result.DateTo = dateTo;
                    }
                }
            }
        }

        result.IsActive =
            result.DateFrom.HasValue &&
            result.DateTo.HasValue &&
            DateTime.Now >= result.DateFrom.Value &&
            DateTime.Now <= result.DateTo.Value.AddDays(1) &&
            result.DateTo.Value < new DateTime(2030, 1, 1);

        return result;
    }

    private static readonly Regex MarkdownRegex =
        new(@"(?<!\w)(RPSM|RPS|Manufacturing_disc)=([^;]*);", RegexOptions.Compiled);

    // RPSM=термін,години1,відсоток1,години2,відсоток2 — діє найближче до кінця терміну вікно.
    // Manufacturing_disc=термін,відсоток1,відсоток2 — останню добу діє відсоток2, до того відсоток1.
    // RPS=термін,години,відсоток — останню добу діє відсоток, до того 25%.
    public static double GetMarkdownPercent(string rule, string[] parts, DateTime now)
    {
        if (!DateTime.TryParseExact(parts[0], "dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var expiry) || now > expiry)
            return 0;

        double Number(int index) =>
            index < parts.Length && double.TryParse(
                parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;

        if (rule == "RPSM")
        {
            return new[] { (Hours: Number(1), Percent: Number(2)), (Hours: Number(3), Percent: Number(4)) }
                .Where(window => window.Hours > 0 && now > expiry.AddHours(-window.Hours))
                .OrderBy(window => window.Hours)
                .Select(window => window.Percent)
                .FirstOrDefault();
        }

        if (now > expiry.AddHours(-24))
            return Number(2);

        return rule == "RPS" ? 25 : Number(1);
    }
}
