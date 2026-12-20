using System.Collections.Generic;

namespace OpenLock;

public sealed class Wanted
{
	public bool On { get; set; }

	public Dictionary<string, string> Options { get; set; } = new Dictionary<string, string>();
}
