using System.Collections.Generic;

namespace OpenLock;

public sealed class State
{
	public Dictionary<string, Installed> Mods { get; set; } = new Dictionary<string, Installed>();
}
