namespace OpenLock;

public sealed record Option(string Key, string Label, string Kind, string Default, Choice[]? Choices = null, string? ShowIf = null);
