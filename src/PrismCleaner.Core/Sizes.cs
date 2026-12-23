namespace PrismCleaner.Core;

public static class Sizes
{
    /// <summary>Same units Windows Explorer uses, so the numbers match what people see there.</summary>
    public static string Format(long bytes) => bytes switch
    {
        < 0 => "-" + Format(-bytes),
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576.0:0} MB",
        < 1024L * 1024 * 1024 * 1024 => bytes < 10L << 30 ? $"{bytes / 1073741824.0:0.0} GB" : $"{bytes / 1073741824.0:N0} GB",
        _ => $"{bytes / 1099511627776.0:0.00} TB",
    };
}
