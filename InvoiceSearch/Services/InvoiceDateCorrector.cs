using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// Repairs invoice dates whose day and month the model swapped, e.g. <c>09/11/2026</c> in a German
/// document read as September 11 instead of November 9.
/// </summary>
public static class InvoiceDateCorrector
{
    private static readonly TimeSpan s_regexTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex s_numericDate = new(
        @"(?<!\d)(\d{1,2})([./])(\d{1,2})\2(\d{4}|\d{2})(?!\d)",
        RegexOptions.CultureInvariant, s_regexTimeout);

    private static readonly Regex s_germanWords = new(
        @"\b(rechnung|rechnungsdatum|belegdatum|datum|betrag|gesamtbetrag|summe|mwst|umsatzsteuer|netto|brutto|zahlbar|leistungszeitraum|kundennummer)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, s_regexTimeout);

    private static readonly Regex s_englishWords = new(
        @"\b(invoice|date|amount|total|subtotal|tax|due|payment|bill|billing)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, s_regexTimeout);

    /// <summary>
    /// Returns the swapped date if the document's date reading is known and the given ISO date only
    /// occurs in the text when read the other way round; otherwise returns <paramref name="invoiceDate"/> unchanged.
    /// If the text does not reveal the reading (e.g. English text with ambiguous dates only), the email's
    /// <paramref name="receivedDate"/> decides: see <see cref="CorrectByReceipt"/>.
    /// </summary>
    public static string? Correct(string? invoiceDate, string documentText, DateTime? receivedDate = null)
    {
        if (!DateOnly.TryParseExact(invoiceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || date.Day > 12 || date.Day == date.Month)
        {
            return invoiceDate;
        }

        var tokens = s_numericDate.Matches(documentText)
            .Select(m => new NumericDate(
                int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture),
                ToFourDigitYear(m.Groups[4].Value),
                m.Groups[2].Value[0]))
            .ToList();

        var swapped = new DateOnly(date.Year, date.Day, date.Month);
        var dayFirst = DetectDayFirst(tokens, documentText);
        if (dayFirst is null)
            return CorrectByReceipt(invoiceDate, date, swapped, tokens, receivedDate);

        var denoted = tokens
            .Select(t => dayFirst.Value ? ToDate(t.Year, t.Second, t.First) : ToDate(t.Year, t.First, t.Second))
            .ToHashSet();

        return !denoted.Contains(date) && denoted.Contains(swapped)
            ? swapped.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : invoiceDate;
    }

    /// <summary>
    /// An invoice cannot be dated well after the email that brought it. If the model's date lies more than
    /// <see cref="InvoiceSearchResult.InvoiceDateToleranceDays"/> days after the receipt (the same limit as the
    /// warning in the overview) and the text contains the date in the swapped reading, which lies on or before the
    /// receipt, the swapped reading is taken. A month-first (US) document is never touched here, because its
    /// reading is known and handled before.
    /// </summary>
    private static string? CorrectByReceipt(
        string? invoiceDate, DateOnly date, DateOnly swapped, List<NumericDate> tokens, DateTime? receivedDate)
    {
        if (receivedDate is not { } received || received == DateTime.MinValue)
            return invoiceDate;

        var receivedDay = DateOnly.FromDateTime(received);
        var swappedInText = tokens.Any(t => t.Year == date.Year
            && ((t.First == date.Month && t.Second == date.Day) || (t.First == date.Day && t.Second == date.Month)));

        return swappedInText
            && date > receivedDay.AddDays(InvoiceSearchResult.InvoiceDateToleranceDays)
            && swapped <= receivedDay
            ? swapped.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : invoiceDate;
    }

    /// <summary>
    /// Unambiguous dates decide first (a day above 12, or the dot that is only used day-first, e.g. in a service period
    /// <c>01/10/2026 - 31/10/2026</c>). Without them a German text means day-first. English text alone decides nothing,
    /// because British invoices are day-first as well.
    /// </summary>
    private static bool? DetectDayFirst(List<NumericDate> tokens, string documentText)
    {
        var dayFirstEvidence = tokens.Any(t => t.Separator == '.' || (t.First > 12 && t.Second <= 12));
        var monthFirstEvidence = tokens.Any(t => t.Separator == '/' && t.Second > 12 && t.First <= 12);

        if (dayFirstEvidence != monthFirstEvidence)
            return dayFirstEvidence;
        if (dayFirstEvidence)
            return null;

        return s_germanWords.Matches(documentText).Count > s_englishWords.Matches(documentText).Count ? true : null;
    }

    private static int ToFourDigitYear(string year)
    {
        var value = int.Parse(year, CultureInfo.InvariantCulture);
        return year.Length == 2 ? 2000 + value : value;
    }

    private static DateOnly? ToDate(int year, int month, int day)
        => month is >= 1 and <= 12 && year is >= 1 and <= 9999 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? new DateOnly(year, month, day)
            : null;

    private sealed record NumericDate(int First, int Second, int Year, char Separator);
}
