namespace OpenLock;

public sealed record ModDef(string Id, string Title, string Group, string Blurb, string Source, Option[] Options, string? Credit = null, string? CreditUrl = null, string? Note = null);
