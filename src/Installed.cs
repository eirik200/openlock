using System.Collections.Generic;

namespace OpenLock;

public sealed record Installed(string File, string Sha256, string Key, SortedDictionary<string, string> Options);
