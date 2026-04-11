using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace PhoneDeck.Models;

public sealed class ErrorLogEntry
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;

    public string Source { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public string? ExceptionType { get; set; }

    public string? StackTrace { get; set; }

    public string? Details { get; set; }

    public int? ExitCode { get; set; }

    [JsonIgnore]
    public string TimestampText => Timestamp.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.CurrentCulture);

    [JsonIgnore]
    public string SourceText => string.IsNullOrWhiteSpace(Source) ? "PhoneDeck" : Source;

    [JsonIgnore]
    public string Summary => string.IsNullOrWhiteSpace(ExceptionType)
        ? Message
        : $"{ExceptionType}: {Message}";

    [JsonIgnore]
    public string FullDetails
    {
        get
        {
            var builder = new StringBuilder();
            builder.AppendLine($"Time: {TimestampText}");
            builder.AppendLine($"Source: {SourceText}");

            if (ExitCode is not null)
            {
                builder.AppendLine($"Exit code: {ExitCode}");
            }

            builder.AppendLine($"Message: {Message}");

            if (!string.IsNullOrWhiteSpace(ExceptionType))
            {
                builder.AppendLine($"Exception: {ExceptionType}");
            }

            if (!string.IsNullOrWhiteSpace(Details))
            {
                builder.AppendLine();
                builder.AppendLine(Details);
            }

            if (!string.IsNullOrWhiteSpace(StackTrace))
            {
                builder.AppendLine();
                builder.AppendLine(StackTrace);
            }

            return builder.ToString().TrimEnd();
        }
    }
}
