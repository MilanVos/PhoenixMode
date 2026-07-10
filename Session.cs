using System;

namespace PhoenixMode;

public class Session
{
    public string DeveloperName { get; set; } = string.Empty;
    public string ProjectTitle { get; set; } = string.Empty;
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public TimeSpan Duration => EndTime - StartTime;
    public decimal HourlyRate { get; set; }
    public decimal Earned => (decimal)Duration.TotalHours * HourlyRate;
    public string Description { get; set; } = string.Empty;
}
