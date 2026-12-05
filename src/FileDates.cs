using System;
using System.Globalization;

namespace CopieSure
{
    [Flags]
    internal enum DateIssue { None = 0, Different = 1, Unavailable = 2 }

    internal sealed class FileDates
    {
        private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

        public DateIssue Issue { get; private set; }
        public string Detail { get; private set; }

        public static FileDates Compare(TreeEntry source, TreeEntry copy, bool portable)
        {
            DateIssue created = Check(source.Created, copy.Created, portable);
            DateIssue modified = Check(source.Modified, copy.Modified, portable);
            var total = created | modified;
            if (total == DateIssue.None) return null;

            string detail = Describe("Création", created, source.Created, copy.Created, portable);
            string modification = Describe("Modification", modified, source.Modified, copy.Modified, portable);
            if (modification.Length != 0) detail += (detail.Length == 0 ? "" : "\n") + modification;
            return new FileDates { Issue = total, Detail = detail };
        }

        private static DateIssue Check(DateTime? source, DateTime? copy, bool portable)
        {
            if (!source.HasValue || !copy.HasValue) return DateIssue.Unavailable;
            long left = source.Value.Ticks, right = copy.Value.Ticks;
            if (portable)
            {
                if (source.Value.Kind == DateTimeKind.Unspecified || copy.Value.Kind == DateTimeKind.Unspecified)
                {
                    left = LocalClock(source.Value).Ticks;
                    right = LocalClock(copy.Value).Ticks;
                }
                left /= TimeSpan.TicksPerSecond;
                right /= TimeSpan.TicksPerSecond;
            }
            return left == right ? DateIssue.None : DateIssue.Different;
        }

        private static string Describe(string label, DateIssue issue, DateTime? source, DateTime? copy, bool portable)
        {
            return issue == DateIssue.None ? "" : label + " — source : " + Print(source, portable) +
                "  ·  copie : " + Print(copy, portable);
        }

        private static DateTime LocalClock(DateTime value)
        {
            return value.Kind == DateTimeKind.Utc ? value.ToLocalTime() : value;
        }

        private static string Print(DateTime? value, bool portable)
        {
            return value.HasValue ? LocalClock(value.Value).ToString(
                portable ? "dd/MM/yyyy HH:mm:ss" : "dd/MM/yyyy HH:mm:ss.FFFFFFF", French) : "indisponible";
        }
    }
}
