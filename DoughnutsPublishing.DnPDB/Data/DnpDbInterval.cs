namespace DoughnutsPublishing.DnPDB;

/// <summary>An INTERVAL of PostgreSQL, whose months, days and time are kept apart. Read it with GetFieldValue, or use it as a parameter;
/// without months, a TimeSpan does as well.</summary>
public readonly record struct DnpDbInterval(int Months, int Days, TimeSpan Time);
