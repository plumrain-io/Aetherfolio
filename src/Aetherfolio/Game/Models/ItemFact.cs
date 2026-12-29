using Aetherfolio.Core;

namespace Aetherfolio.Game;

public sealed record ItemFact(uint Id, string Name, string Category, bool CanHq, uint IconId = 0, ItemDefinition? Definition = null);
