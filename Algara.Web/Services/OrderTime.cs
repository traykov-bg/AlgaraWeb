namespace Algara.Web.Services;

// Orders and their history use UTC in the application. Administrative dates follow the Sofia business day.
public static class OrderTime
{
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");

    public static DateTime InSofia(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, Sofia);

    public static DateOnly Day(DateTime utc) => DateOnly.FromDateTime(InSofia(utc));

    public static DateTime StartUtc(DateOnly day) => TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), Sofia);
}
