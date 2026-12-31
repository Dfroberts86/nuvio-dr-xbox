using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace NuvioXbox.Helpers
{
    /// <summary>
    /// Parses and formats episode release/air dates from addon metadata.
    /// Handles plain calendar dates, ISO timestamps with an offset, local
    /// datetimes and TMDB's date-only season-millisecond marker.
    /// </summary>
    public static class EpisodeAirDates
    {
        private static readonly Regex IsoDatePattern =
            new Regex(@"(?<!\d)\d{4}-\d{2}-\d{2}(?!\d)", RegexOptions.Compiled);

        private static readonly Regex SeasonMarkerPattern =
            new Regex(@"^\d{4}-\d{2}-\d{2}T00:00:00\.(\d{1,7})Z$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static bool TryParseLocalDate(string raw, out DateTime localDate)
        {
            localDate = default(DateTime);
            string value = (raw ?? string.Empty).Trim();
            if (value.Length == 0) return false;

            // TMDB addons encode a date-only season calendar value as UTC
            // midnight plus the season number in milliseconds (e.g. .003Z).
            // That must stay on the calendar date the provider supplied rather
            // than shifting backwards/forwards in the viewer's timezone.
            if (IsSeasonMillisecondMarker(value) &&
                TryParseExactDate(value.Substring(0, 10), out localDate))
            {
                return true;
            }

            if (TryParseExactDate(value, out localDate)) return true;

            if (TryParseExplicitInstant(value, out var instant))
            {
                localDate = instant.ToLocalTime().Date;
                return true;
            }

            if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var local))
            {
                localDate = local.Date;
                return true;
            }

            var match = IsoDatePattern.Match(value);
            if (match.Success && TryParseExactDate(match.Value, out localDate)) return true;

            return false;
        }

        public static bool IsAired(string raw)
        {
            string value = (raw ?? string.Empty).Trim();
            if (value.Length == 0) return true;

            if (IsSeasonMillisecondMarker(value))
            {
                return TryParseExactDate(value.Substring(0, 10), out var markerDate) &&
                       markerDate.Date <= DateTime.Today;
            }

            if (TryParseExplicitInstant(value, out var instant))
                return instant.ToUniversalTime() <= DateTimeOffset.UtcNow;

            if (TryParseLocalDate(value, out var localDate))
                return localDate.Date <= DateTime.Today;

            // Unknown release dates should not hide an episode from next-up
            // or playback; treat them as available.
            return true;
        }

        public static string FormatCardLabel(string raw, bool available = true)
        {
            bool parsed = TryParseLocalDate(raw, out var date);
            string label = string.Empty;
            if (parsed)
            {
                string dateText = FormatLongDate(date);
                bool aired = IsAired(raw);
                int days = (date.Date - DateTime.Today).Days;
                if (!aired || days > 0)
                {
                    if (days <= 0) label = "Airs Today  \u2022  " + dateText;
                    else if (days == 1) label = "Airs Tomorrow  \u2022  " + dateText;
                    else if (days <= 7) label = "Airs in " + days + " days  \u2022  " + dateText;
                    else label = "Airs " + dateText;
                }
                else
                {
                    label = days == 0 ? "Aired Today  \u2022  " + dateText : "Aired " + dateText;
                }
            }

            if (!available)
                label = label.Length == 0 ? "Unavailable" : label + "  \u2022  Unavailable";
            return label;
        }

        public static string FormatCompactLabel(string raw, bool available = true)
        {
            bool parsed = TryParseLocalDate(raw, out var date);
            string label = string.Empty;
            if (parsed)
            {
                bool aired = IsAired(raw);
                int days = (date.Date - DateTime.Today).Days;
                if (!aired || days > 0)
                {
                    if (days <= 0) label = "Airs Today";
                    else if (days == 1) label = "Airs Tomorrow";
                    else if (days <= 7) label = "Airs in " + days + " days";
                    else label = "Airs " + FormatShortDate(date);
                }
                else
                {
                    label = FormatShortDate(date);
                }
            }

            if (!available)
                label = label.Length == 0 ? "Unavailable" : label + "  \u2022  Unavailable";
            return label;
        }

        private static bool TryParseExactDate(string value, out DateTime date)
        {
            return DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date);
        }

        private static bool IsSeasonMillisecondMarker(string value)
        {
            var match = SeasonMarkerPattern.Match(value);
            if (!match.Success) return false;
            long ms;
            return long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ms) &&
                   ms > 0;
        }

        private static bool HasExplicitOffset(string value)
        {
            string trimmed = value.Trim();
            if (trimmed.EndsWith("Z", StringComparison.OrdinalIgnoreCase)) return true;

            int timeStart = trimmed.IndexOf('T');
            if (timeStart < 0) timeStart = trimmed.IndexOf(' ');
            if (timeStart < 0) return false;

            for (int i = trimmed.Length - 1; i > timeStart; i--)
            {
                char c = trimmed[i];
                if (c == '+' || c == '-')
                {
                    int length = trimmed.Length - i;
                    return length == 5 || length == 6; // +HHMM or +HH:MM
                }
            }
            return false;
        }

        private static bool TryParseExplicitInstant(string value, out DateTimeOffset instant)
        {
            instant = default(DateTimeOffset);
            if (!HasExplicitOffset(value)) return false;
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out instant);
        }

        private static string FormatLongDate(DateTime date)
        {
            return date.ToString("MMMM d, yyyy", CultureInfo.CurrentCulture);
        }

        private static string FormatShortDate(DateTime date)
        {
            return date.Year == DateTime.Today.Year
                ? date.ToString("MMM d", CultureInfo.CurrentCulture)
                : date.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
        }
    }
}
