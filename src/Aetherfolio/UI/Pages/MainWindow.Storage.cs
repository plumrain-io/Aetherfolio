using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private bool showSlotView = true;
    private StorageLocation? locatedSlot;
    private ref string minimumQuantity => ref ItemComponents.Minimum;
    private ref string maximumQuantity => ref ItemComponents.Maximum;
    private ref long? observedMinimum => ref ItemComponents.ObservedMinimum;
    private ref long? observedMaximum => ref ItemComponents.ObservedMaximum;
    private ref long observedFilterReset => ref ItemComponents.ObservedReset;
    private readonly HashSet<uint> failedIcons = [];
    private IReadOnlyList<StorageContainer>? previewStorage;
    private uint? previewContainer;
    private Dictionary<(string Source, int Owner), StorageIllustrativeGroup> storagePreviews = [];
    private readonly StorageMatchNavigator storageMatches = new();
    private IReadOnlyList<StorageContainer>? matchStorage;
    private IReadOnlySet<ItemKey>? matchItems;
    private (InventorySourceFilter Source, int Owner, uint? Container) matchScope;
    private void ReleaseStorageViewCaches()
    {
        itemProjection.Release();
        matchStorage = null;
        matchItems = null;
        storageMatches.Reset();
        previewStorage = null;
        storagePreviews.Clear();
    }
    private const ushort HqGlyph = 0xE03C;
    private string SourceOwnerLabel(string source, int owner) => StorageLabels.SourceOwner(state, source, owner);
    private string OwnerLabel(int owner) => StorageLabels.Owner(state, owner);
    private string RetainerChoiceLabel(RetainerOwner owner) => OwnerLabel(owner.Alias)
        + (owner.InventoryCapturedAt is null ? " · " + T("storage.retainerUnobserved") : "");
    private string StorageContainerLabel(uint container) => StorageLabels.Container(state, container);
    private string LocationLabel(StorageLocation location) => StorageLabels.Location(state, location);
    private void DrawInventoryContent(float height)
    {
        if (!itemBatchMode && showSlotView && state.BrowseScope == ItemBrowseScope.Inventory)
        {
            itemProjection.Release();
            DrawStorageSlots(height);
        }
        else
        {
            DrawItemRows(height);
            DrawItemPagination();
        }
    }
    private void DrawStorageFilters()
    {
        if (!ImGui.BeginTable("items.sources", 1, ImGuiTableFlags.SizingStretchSame))
            return;
        var changed = false;
        try
        {
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(T("storage.container"));
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("###items.container", state.BrowseContainer is { } c ? StorageContainerLabel(c) : T("browse.all")))
            {
                try
                {
                    if (ImGui.Selectable(Label("browse.all", "container.all"), state.BrowseContainer is null))
                    {
                        state.BrowseContainer = null;
                        changed = true;
                    }
                    foreach (var container in state.Storage.Where(x => ItemBrowser.MatchesSource(x.Source, x.Owner, x.Container, state.CurrentItemQuery() with { Container = null })).Select(x => x.Container).Distinct().Order())
                        if (ImGui.Selectable(StorageContainerLabel(container) + "###container." + container, state.BrowseContainer == container))
                        {
                            state.BrowseContainer = container;
                            changed = true;
                        }
                }
                finally
                {
                    ImGui.EndCombo();
                }
            }
        }
        finally
        {
            ImGui.EndTable();
        }
        if (changed)
            state.BrowseItems();
    }
    private void DrawStorageSourceChoice()
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(T("storage.source"));
        ImGui.SameLine();
        if (InventorySourceChoices.DrawCompact("items.source", state.BrowseSource, key => T(key), out var source))
        {
            state.BrowseSource = source;
            state.BrowseOwner = 0;
            state.BrowseContainer = null;
            state.BrowseItems();
        }
        if (state.BrowseSource is not (InventorySourceFilter.Retainers or InventorySourceFilter.All))
            return;
        // 雇员是库存来源的直接下一级选择，不再藏在高级筛选里。
        var owners = state.RetainerInventory.Owners;
        if (state.BrowseOwner != 0 && !owners.Any(x => x.Alias == state.BrowseOwner))
            SetStorageOwner(0);
        var needed = ImGui.CalcTextSize(T("storage.retainerChoice")).X + Theme.Space(198);
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (right - ImGui.GetItemRectMax().X >= needed + ImGui.GetStyle().ItemSpacing.X)
            ImGui.SameLine();
        ImGui.TextUnformatted(T("storage.retainerChoice"));
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Math.Min(Theme.Space(180), ImGui.GetContentRegionAvail().X));
        var preview = owners.Count == 0 ? T("storage.noRetainerCache")
            : state.BrowseOwner == 0 ? T("storage.allRetainers") : RetainerChoiceLabel(owners.First(x => x.Alias == state.BrowseOwner));
        ImGui.BeginDisabled(owners.Count == 0);
        try
        {
            // 全部加十位雇员一次展开；只在视口空间不足时由ImGui限制高度。
            var popupHeight = ImGui.GetTextLineHeightWithSpacing() * Math.Max(1, owners.Count + 1)
                - ImGui.GetStyle().ItemSpacing.Y + ImGui.GetStyle().WindowPadding.Y * 2;
            ImGui.SetNextWindowSizeConstraints(new(0, 0), new(float.MaxValue, popupHeight));
            if (TextChoice.BeginCombo("storage.owner", preview, ImGuiComboFlags.HeightLargest))
            {
                try
                {
                    if (ImGui.Selectable(Label("storage.allRetainers", "owner.all"), state.BrowseOwner == 0))
                        SetStorageOwner(0);
                    foreach (var owner in owners)
                    {
                        var label = RetainerChoiceLabel(owner);
                        if (TextChoice.Draw("storage.owner." + owner.Alias, label, state.BrowseOwner == owner.Alias))
                            SetStorageOwner(owner.Alias);
                    }
                }
                finally
                {
                    ImGui.EndCombo();
                }
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T("storage.retainerCacheHint"));
    }
    private void SetStorageOwner(int owner)
    {
        state.BrowseOwner = owner;
        state.BrowseContainer = null;
        state.BrowseItems();
    }

    private string HoldingsTooltip(ItemKey item, ItemHoldings holdings)
    {
        var lines = new List<string>
        {
            state.Game.FindItem(item.ItemId)?.Name ?? "#" + item.ItemId,
            $"#{item.ItemId} · {(item.IsHQ ? "HQ" : "NQ")}"
        };
        lines.AddRange(HoldingsLines(holdings));
        return string.Join("\n", lines);
    }
    private List<string> HoldingsLines(ItemHoldings holdings)
    {
        var lines = new List<string>
        {
            T("storage.currentQuantity", new { count = state.FormatCount(holdings.Current.Quantity),
                quality = T("ui.inventoryQuality." + holdings.Current.Quality.ToString().ToLowerInvariant()) }),
            holdings.RetainersKnownQuantity is { } known
                ? T("storage.retainerKnownQuantity", new { count = state.FormatCount(known) }) : T("storage.retainerUnknownQuantity")
        };
        lines.Add(T("storage.source.equipped") + " · " + state.FormatCount(holdings.EquippedKnownQuantity));
        lines.Add(T("storage.source.armory") + " · " + state.FormatCount(holdings.ArmoryKnownQuantity));
        lines.Add(holdings.SaddlebagKnownQuantity is { } saddle
            ? T("storage.saddlebagKnownQuantity", new
            {
                count = state.FormatCount(saddle)
            }) : T("storage.saddlebagUnknownQuantity"));
        if (holdings.NormalSaddlebagKnownQuantity is { } normal)
            lines.Add(T("storage.saddlebagNormalQuantity", new
            {
                count = state.FormatCount(normal)
            }));
        if (holdings.PremiumSaddlebagKnownQuantity is { } premium)
            lines.Add(T("storage.saddlebagPremiumQuantity", new
            {
                count = state.FormatCount(premium)
            }));
        foreach (var sale in holdings.RetainerMarkets)
            lines.Add(T("storage.retainerMarketQuantity", new
            {
                owner = OwnerLabel(sale.Owner),
                count = (sale.Estimated ? "≈" : "") + state.FormatCount(sale.KnownQuantity)
            }));
        foreach (var owner in holdings.Retainers.Take(4))
            lines.Add(T("storage.retainerOwnerQuantity", new
            {
                owner = OwnerLabel(owner.Owner),
                count = state.FormatCount(owner.KnownQuantity)
            }));
        if (holdings.Retainers.Count > 4)
            lines.Add(T("storage.moreRetainers", new
            {
                count = holdings.Retainers.Count - 4
            }));
        return lines;
    }
    private bool DrawQuantityFilters()
    {
        var changed = false;
        var maximumInput = Math.Max(PolicyQuantityInput.EditorMaximum(state.BrowseMin), PolicyQuantityInput.EditorMaximum(state.BrowseMax));
        var columnWidth = NumberInput.Width(maximumInput) + ImGui.GetStyle().CellPadding.X * 2;
        var available = ImGui.GetContentRegionAvail().X;
        var columns = available >= columnWidth * 4 ? 4 : available >= columnWidth * 2 ? 2 : 1;
        if (!ImGui.BeginTable("items.numericFilters", columns, ImGuiTableFlags.SizingStretchSame))
            return false;
        try
        {
            // 清除筛选后同步草稿；输入非法值时保留草稿并显示错误，沿用上次有效查询。
            if (observedFilterReset != state.FilterResetRevision)
            {
                observedFilterReset = state.FilterResetRevision;
                minimumQuantity = "";
                maximumQuantity = "";
                observedMinimum = null;
                observedMaximum = null;
            }
            if (state.BrowseMin != observedMinimum)
            {
                observedMinimum = state.BrowseMin;
                minimumQuantity = observedMinimum?.ToString(state.Text.Culture) ?? "";
            }
            if (state.BrowseMax != observedMaximum)
            {
                observedMaximum = state.BrowseMax;
                maximumQuantity = observedMaximum?.ToString(state.Text.Culture) ?? "";
            }
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(T("storage.minimum"));
            NumberInput.SetWidth(maximumInput);
            var edited = NumberInput.Text("###items.minimum", "", ref minimumQuantity, maximumInput);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(T("storage.maximum"));
            NumberInput.SetWidth(maximumInput);
            edited |= NumberInput.Text("###items.maximum", "", ref maximumQuantity, maximumInput);
            var minValid = minimumQuantity.Length == 0 || PolicyQuantityInput.TryParseEdit(minimumQuantity, observedMinimum, out _);
            var maxValid = maximumQuantity.Length == 0 || PolicyQuantityInput.TryParseEdit(maximumQuantity, observedMaximum, out _);
            if (minValid && maxValid)
            {
                long? min = minimumQuantity.Length == 0 ? null : long.Parse(minimumQuantity, System.Globalization.CultureInfo.InvariantCulture);
                long? max = maximumQuantity.Length == 0 ? null : long.Parse(maximumQuantity, System.Globalization.CultureInfo.InvariantCulture);
                if (min > max)
                    Theme.Wrapped(T("storage.invalidRange"), color: Theme.Warning);
                else if (edited)
                {
                    state.BrowseMin = observedMinimum = min;
                    state.BrowseMax = observedMaximum = max;
                    changed = true;
                }
            }
            else
                Theme.Wrapped(T("ui.item.invalidRetain"), color: Theme.Warning);
            ImGui.TableNextColumn();
            var status = state.BrowseStatus is null ? 0 : (int)state.BrowseStatus + 1;
            if (ChoiceFilter("storage.status", "items.status", ["browse.all", "ui.inventoryQuality.fresh", "ui.inventoryQuality.stale", "ui.inventoryQuality.unavailable", "ui.inventoryQuality.unknown"], ref status))
            {
                state.BrowseStatus = status == 0 ? null : (DataQuality)(status - 1);
                changed = true;
            }
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(T("storage.order"));
            var reverse = state.BrowseReverse;
            if (ImGui.Checkbox(Label("storage.reverse", "items.reverse"), ref reverse))
            {
                state.BrowseReverse = reverse;
                changed = true;
            }
        }
        finally
        {
            ImGui.EndTable();
        }
        return changed;
    }
    private void DrawStorageSlots(float height)
    {
        var containers = state.Storage.Where(x => ItemBrowser.MatchesSource(x.Source, x.Owner, x.Container, state.CurrentItemQuery())).ToArray();
        if (!ReferenceEquals(previewStorage, state.Storage) || previewContainer != state.BrowseContainer)
        {
            previewStorage = state.Storage;
            previewContainer = state.BrowseContainer;
            storagePreviews = StorageIllustrativeGrid.Build(state.Storage.Where(x => state.BrowseContainer is null || x.Container == state.BrowseContainer),
                id => state.Game.FindItem(id)?.Definition?.StackSize).ToDictionary(x => (x.Source, x.Owner));
        }
        var scope = (state.BrowseSource, state.BrowseOwner, state.BrowseContainer);
        if (!ReferenceEquals(matchStorage, state.Storage) || !ReferenceEquals(matchItems, state.ItemResults.MatchingItems) || matchScope != scope)
        {
            matchStorage = state.Storage;
            matchItems = state.ItemResults.MatchingItems;
            matchScope = scope;
            storageMatches.Update(containers, state.ItemResults.MatchingItems, storagePreviews);
        }
        var headerStart = ImGui.GetCursorPosY();
        if (state.BrowseSource == InventorySourceFilter.Retainers && state.BrowseOwner != 0
            && state.RetainerInventory.Owners.FirstOrDefault(x => x.Alias == state.BrowseOwner) is { } selectedRetainer)
        {
            if (selectedRetainer.InventoryCapturedAt is { } quantityAt)
                ImGui.TextDisabled(T("storage.retainerQuantityAt", new
                {
                    time = quantityAt.ToLocalTime().ToString("g", state.Text.Culture)
                }));
            if (selectedRetainer.PositionCapturedAt is { } positionAt)
                ImGui.TextDisabled(T("storage.retainerPositionAt", new
                {
                    time = positionAt.ToLocalTime().ToString("g", state.Text.Culture)
                }));
            else if (selectedRetainer.HistoricalPositionCapturedAt is { } historyAt
                && storagePreviews.ContainsKey(("retainer", selectedRetainer.Alias)))
                Theme.Wrapped(T("storage.retainerHistoricalPositionAt", new
                {
                    time = historyAt.ToLocalTime().ToString("g", state.Text.Culture)
                }), color: Theme.Warning);
        }
        var canNavigate = !state.ItemsBusy && !state.ItemBrowseFailed && storageMatches.Targets.Count > 0;
        if (!canNavigate)
            ImGui.BeginDisabled();
        try
        {
            if (ImGui.Button(Label("storage.previousMatch", "storage.match.previous")))
                storageMatches.Move(-1);
            ActionFlow.Next(T("storage.nextMatch"));
            if (ImGui.Button(Label("storage.nextMatch", "storage.match.next")))
                storageMatches.Move(1);
            ActionFlow.Next(T("storage.locateMatch"));
            if (ImGui.Button(Label("storage.locateMatch", "storage.match.locate")))
                storageMatches.Locate();
        }
        finally
        {
            if (!canNavigate)
                ImGui.EndDisabled();
        }
        var matchCountLabel = T("storage.matchCount", new
        {
            current = storageMatches.Index + 1,
            total = storageMatches.Targets.Count
        });
        ActionFlow.Next(matchCountLabel);
        ImGui.TextUnformatted(matchCountLabel);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("storage.matchHint"));
        height = Math.Max(1, height - (ImGui.GetCursorPosY() - headerStart));
        Child("items.slots", new(0, height), false, () =>
        {
            var restoringScroll = ItemComponents.RestoreSlotScroll;
            if (restoringScroll)
                ImGui.SetScrollY(state.ItemPage.SlotScrollY);
            ItemComponents.RestoreSlotScroll = false;
            try
            {
                if (state.BrowseSource == InventorySourceFilter.Saddlebags)
                {
                    var hints = new List<string> { T("storage.saddlebagCacheHint") };
                    foreach (var group in Enum.GetValues<SaddlebagGroup>())
                    {
                        var at = state.SaddlebagInventory.CapturedAt(group);
                        hints.Add(at is null ? T(group == SaddlebagGroup.Normal ? "storage.saddlebagUnknown" : "storage.premiumSaddlebagUnknown")
                            : T("storage.saddlebagCaptured", new
                            {
                                pages = group == SaddlebagGroup.Normal ? "1、2" : "3、4",
                                time = at.Value.ToLocalTime().ToString("g", state.Text.Culture)
                            }));
                    }
                    Theme.StatusLine(T("storage.saddlebagStatus", new
                    {
                        normal = T("ui.saddlebagState." + state.SaddlebagInventory.State(SaddlebagGroup.Normal).ToString().ToLowerInvariant()),
                        premium = T("ui.saddlebagState." + state.SaddlebagInventory.State(SaddlebagGroup.Premium).ToString().ToLowerInvariant())
                    }),
                        string.Join("\n", hints), Theme.Muted, showIndicator: false);
                }
                if (containers.Length == 0)
                {
                    var unobserved = state.BrowseSource == InventorySourceFilter.Retainers
                        && state.RetainerInventory.Owners.Any(x => x.Alias == state.BrowseOwner && x.InventoryCapturedAt is null);
                    Theme.Wrapped(T(unobserved ? "storage.retainerUnobservedHint" : "storage.noContainers"), true);
                    return;
                }
                // 固定紧凑网格；宽窗口只增加并排容器数，不拉伸槽位间距。
                using var gridStyle = new StyleScope()
                    .Var(ImGuiStyleVar.CellPadding, new Vector2(Theme.Space(3), Theme.Space(2)))
                    .Var(ImGuiStyleVar.ItemSpacing, new Vector2(Theme.Space(4), Theme.Space(4)));
                var size = new Vector2(Theme.Space(42));
                var bagWidth = 5 * (size.X + ImGui.GetStyle().CellPadding.X * 2);
                var crystalGrid = new CrystalGrid(state.Text, size.X);
                var firstOwner = true;
                foreach (var owner in containers.GroupBy(x => (x.Source, x.Owner)))
                {
                    ImGui.PushID($"{owner.Key.Source}.{owner.Key.Owner}");
                    try
                    {
                        var bags = StorageMatchNavigator.Pages(owner).ToArray();
                        var crystals = owner.Where(x => x.PositionKind == SlotPositionKind.Display && x.Container is 2001 or 12001).ToArray();
                        storagePreviews.TryGetValue(owner.Key, out var preview);
                        // 姓名与分隔线建立储物处边界；时效说明放悬停，不逐人重复历史徽标。
                        if (!firstOwner)
                            ImGui.Dummy(new(0, Theme.Space(16)));
                        firstOwner = false;
                        ImGui.Separator();
                        ImGui.TextUnformatted(SourceOwnerLabel(owner.Key.Source, owner.Key.Owner));
                        if (ImGui.IsItemHovered())
                        {
                            var hint = T(owner.Key.Source == "current" ? "storage.displayOrder"
                                : owner.Key.Source == "equipped" ? "storage.equippedHint"
                                : owner.Key.Source == "armory" ? "storage.armoryHint"
                                : owner.Key.Source == "saddlebag" ? "storage.saddlebagCacheHint" : "storage.cacheHint");
                            if (owner.Key.Source == "retainer" && state.RetainerInventory.Owners.FirstOrDefault(x => x.Alias == owner.Key.Owner)?.InventoryCapturedAt is { } at)
                                hint += "\n" + T("storage.capturedAt", new
                                {
                                    time = at.ToLocalTime().ToString("g", state.Text.Culture)
                                });
                            Theme.Tooltip(hint);
                        }
                        ImGui.Dummy(new(0, Theme.Space(4)));
                        DrawStoragePages(bags, preview, crystals, crystalGrid, bagWidth, size);
                        if (owner.Key.Source == "retainer" && state.BrowseContainer is null or RetainerMarketSnapshot.ContainerId)
                        {
                            var market = owner.FirstOrDefault(x => x.Container == RetainerMarketSnapshot.ContainerId);
                            ImGui.Spacing();
                            ImGui.Separator();
                            ImGui.TextColored(Theme.Accent, T("storage.retainerMarket"));
                            var marketAt = state.RetainerInventory.Owners.FirstOrDefault(x => x.Alias == owner.Key.Owner)?.MarketCapturedAt;
                            if (ImGui.IsItemHovered())
                                Theme.Tooltip(T("storage.retainerMarketHint") + (marketAt is { } at
                                ? "\n" + T("storage.capturedAt", new
                                {
                                    time = at.ToLocalTime().ToString("g", state.Text.Culture)
                                }) : ""));
                            if (market is null)
                                Theme.Wrapped(T("storage.retainerMarketUnobserved"), true);
                            else if (market.RosterListings is { } listings)
                            {
                                ImGui.TextUnformatted(T("retainer.page.marketListings", new
                                {
                                    count = listings,
                                    free = RetainerMarketSnapshot.Capacity - listings
                                }));
                                if (market.Slots.FirstOrDefault() is { Item: { } item } total)
                                {
                                    var name = state.Game.FindItem(item.ItemId)?.Name ?? "#" + item.ItemId;
                                    Theme.Wrapped(name + (item.IsHQ ? " HQ" : " NQ") + " · ≈" + state.FormatCount(total.Quantity)
                                        + " · " + T("storage.marketEstimate"), true);
                                }
                                else if (listings > 0)
                                    Theme.Wrapped(T("storage.retainerMarketUnobserved"), true);
                            }
                            else
                            {
                                var cells = market.Layout();
                                DrawStoragePage("market", "", cells.Count, size,
                                    slot => DrawStorageCell(market, cells[slot], slot, size));
                            }
                        }
                    }
                    finally
                    {
                        ImGui.PopID();
                    }
                }
            }
            finally
            {
                // 请求只用于当前快照；切换排序或物品已移动时不在后续帧重放。
                locatedSlot = null;
                if (!restoringScroll)
                    state.ItemPage.SlotScrollY = ImGui.GetScrollY();
            }
        });
    }

    private void DrawStoragePages(IReadOnlyList<StorageContainer> bags, StorageIllustrativeGroup? preview,
        IReadOnlyList<StorageContainer> crystals, CrystalGrid crystalGrid, float bagWidth, Vector2 size)
    {
        if (preview is not null)
        {
            Theme.Wrapped(T("storage.illustrativeOrder"), color: Theme.Warning);
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T(preview.HasRawPositions ? "storage.rawOrderPending" : "storage.quantityPositionsPending"));
            if (preview.Cells.Count == 0)
                Theme.Wrapped(T("storage.noKnownItems"), true);
            if (preview.OmittedRows > 0)
                Theme.Wrapped(T("storage.previewLimited", new
                {
                    count = preview.OmittedRows
                }), color: Theme.Warning);
        }
        var pages = bags.Count + (preview?.PageCount ?? 0);
        var blocks = pages + (crystals.Count > 0 ? 1 : 0);
        if (blocks == 0)
            return;
        var source = bags.FirstOrDefault()?.Source ?? preview?.Source ?? crystals.FirstOrDefault()?.Source;
        var availableWidth = ImGui.GetContentRegionAvail().X;
        if (bags is [{ Source: "equipped" } equipment])
        {
            var cells = equipment.Layout();
            var grid = StorageMatchNavigator.EquippedGrid;
            DrawStoragePage("equipped", "", grid.Count, size, index =>
            {
                // 只跳过排版留白，未穿戴的部位仍保留真实空格和部位提示。
                if (grid[index] is { } slot && slot < cells.Count)
                    DrawStorageCell(equipment, cells[slot], slot, size);
            });
            return;
        }
        if (source == "armory")
        {
            // 每部位一个独立页块。按实际容量画到末格，灵魂水晶的末行只有一格。
            var partsPerRow = Math.Clamp((int)(availableWidth / (bagWidth + Theme.Space(12))), 1, bags.Count);
            DrawStoragePageGrid("armory.parts", bags.Count, partsPerRow, bagWidth, DrawPage);
            return;
        }
        var crystalWidth = crystals.Count > 0 ? crystalGrid.Width : 0;
        // 四页主包/鞍囊按实际宽度选择一行四页、两行两页或纵排。
        // 水晶只在剩余横向空间足够时放在右侧，页内真实槽位不变。
        if (source is "current" or "saddlebag")
        {
            var gap = Theme.Space(18);
            var arrangement = StoragePageArrangement.Choose(availableWidth, bagWidth, gap, pages, crystalWidth);
            var gridWidth = arrangement.Columns * bagWidth + (arrangement.Columns - 1) * gap;
            if (arrangement.CrystalsBeside && ImGui.BeginTable("storage.personal.layout", 2,
                ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoHostExtendX))
            {
                try
                {
                    ImGui.TableSetupColumn("###bags", ImGuiTableColumnFlags.WidthFixed, gridWidth);
                    ImGui.TableSetupColumn("###crystals", ImGuiTableColumnFlags.WidthFixed, crystalWidth);
                    ImGui.TableNextColumn();
                    DrawStoragePageGrid("personal.pages", pages, arrangement.Columns, bagWidth, DrawPage);
                    ImGui.TableNextColumn();
                    DrawCrystalContainers(crystals, crystalGrid);
                }
                finally
                {
                    ImGui.EndTable();
                }
            }
            else
            {
                DrawStoragePageGrid("personal.pages", pages, arrangement.Columns, bagWidth, DrawPage);
                if (crystals.Count > 0)
                    DrawCrystalContainers(crystals, crystalGrid);
            }
            return;
        }
        // 雇员保留五包加水晶的3+2排布；窄窗口按可用宽度回流。
        var pitch = bagWidth + Theme.Space(12);
        var extra = Math.Max(0, crystalWidth - bagWidth);
        var columns = Math.Clamp((int)((availableWidth - extra) / pitch), 1, Math.Min(3, blocks));
        var crystalColumn = pages % columns;
        using var pageSpacing = new StyleScope().Var(ImGuiStyleVar.CellPadding, new Vector2(Theme.Space(6), Theme.Space(6)));
        if (!ImGui.BeginTable("storage.pages", columns, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoHostExtendX))
            return;
        try
        {
            for (var column = 0; column < columns; column++)
                ImGui.TableSetupColumn("###page." + column, ImGuiTableColumnFlags.WidthFixed,
                    column == crystalColumn ? bagWidth + extra : bagWidth);
            for (var page = 0; page < pages; page++)
            {
                ImGui.TableNextColumn();
                DrawPage(page);
            }
            if (crystals.Count > 0)
            {
                ImGui.TableNextColumn();
                DrawCrystalContainers(crystals, crystalGrid);
            }
        }
        finally
        {
            ImGui.EndTable();
        }

        void DrawPage(int page)
        {
            if (page < bags.Count)
            {
                var container = bags[page];
                var cells = container.Layout();
                var title = StorageContainerLabel(container.Container);
                if (container.Source == "armory")
                {
                    if (container.IsComplete)
                        title += $"  {container.OccupiedSlots}/{container.Capacity}";
                    if (container.PositionKind == SlotPositionKind.Storage)
                        title += " · " + T("storage.armoryStorageOrder");
                }
                DrawStoragePage("bag." + container.Container, title, cells.Count, size,
                    slot => DrawStorageCell(container, cells[slot], slot, size));
                return;
            }
            if (preview is null)
                return;
            var previewPage = page - bags.Count;
            var firstIndex = previewPage * 35;
            DrawStoragePage("preview." + previewPage, T("storage.previewPage", new
            {
                number = previewPage + 1
            }), 35, size, slot =>
            {
                var index = firstIndex + slot;
                if (index < preview.Cells.Count)
                    DrawStoragePreviewCell(preview, index, size);
                else
                    DrawStoragePreviewPlaceholder(size);
            });
        }
    }

    private void DrawStoragePageGrid(string id, int pages, int columns, float bagWidth, Action<int> drawPage)
    {
        using var pageSpacing = new StyleScope().Var(ImGuiStyleVar.CellPadding, new Vector2(Theme.Space(6), Theme.Space(6)));
        ImGui.PushID(id);
        try
        {
            if (!ImGui.BeginTable("grid", columns, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoHostExtendX))
                return;
            try
            {
                for (var column = 0; column < columns; column++)
                    ImGui.TableSetupColumn("###page." + column, ImGuiTableColumnFlags.WidthFixed, bagWidth);
                for (var page = 0; page < pages; page++)
                {
                    ImGui.TableNextColumn();
                    drawPage(page);
                }
            }
            finally
            {
                ImGui.EndTable();
            }
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private static void DrawStoragePreviewPlaceholder(Vector2 size)
    {
        var position = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(position, position + size, ImGui.ColorConvertFloat4ToU32(Theme.Inset));
        draw.AddRect(position, position + size, ImGui.ColorConvertFloat4ToU32(Theme.Border));
        // 仅补齐示意页外观，不生成空位事实、格号、可点击动作或导航目标。
    }

    private void DrawStoragePreviewCell(StorageIllustrativeGroup group, int index, Vector2 size)
    {
        var cell = group.Cells[index];
        var target = new StorageMatchTarget(group.Source, group.Owner, cell.Item, PreviewIndex: index);
        var focused = storageMatches.Current == target;
        var matched = !state.ItemsBusy && !state.ItemBrowseFailed && state.ItemResults.MatchingItems.Contains(cell.Item);
        var fact = state.Game.FindItem(cell.Item.ItemId);
        var position = ImGui.GetCursorScreenPos();
        using (var style = Theme.Button(false, focused || state.ItemPage.SelectedKey == cell.Item))
            if (ImGui.Button("###preview", size) && fact is not null)
            {
                var wasOpen = state.ItemInformation.IsOpen;
                state.SelectItem(fact, cell.Item.IsHQ);
                if (!wasOpen && CanAttachInformation)
                    Information?.Attach();
            }
        var hovered = ImGui.IsItemHovered();
        if (fact is not null)
            DrawItemContextMenu(fact, cell.Item);
        DrawInventoryItemIcon(cell.Item, cell.Quantity, matched, position, size);
        if (cell.Kind == PreviewQuantityKind.ItemTotal)
            ImGui.GetWindowDrawList().AddText(position + new Vector2(2), ImGui.ColorConvertFloat4ToU32(Theme.Warning), "Σ");
        if (storageMatches.Consume(target))
            ImGui.SetScrollHereY(0.5f);
        if (focused)
            ImGui.GetWindowDrawList().AddRect(position, position + size, ImGui.ColorConvertFloat4ToU32(Theme.Accent), 0, ImDrawFlags.None, Theme.Space(2));
        if (!hovered || ImGui.IsPopupOpen("item.context"))
            return;
        var quantityKey = cell.Kind switch
        {
            PreviewQuantityKind.CapturedStack => "storage.slotQuantity",
            PreviewQuantityKind.EstimatedStack => "storage.previewStackQuantity",
            _ => "storage.previewTotalQuantity"
        };
        ItemTooltip.Show(state, textures, fact, SourceOwnerLabel(group.Source, group.Owner) + " · "
            + T(quantityKey, new
            {
                count = state.FormatCount(cell.Quantity)
            }) + "\n" + T("storage.illustrativeOrder"),
            cell.Item.IsHQ);
    }

    private static void DrawStoragePage(string id, string title, int cellCount, Vector2 size, Action<int> drawCell)
    {
        ImGui.PushID(id);
        try
        {
            if (title.Length > 0)
                ImGui.TextUnformatted(title);
            using var slotSpacing = new StyleScope().Var(ImGuiStyleVar.CellPadding, new Vector2(Theme.Space(3), Theme.Space(2)));
            if (!ImGui.BeginTable("grid", 5, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoHostExtendX))
                return;
            try
            {
                for (var column = 0; column < 5; column++)
                    ImGui.TableSetupColumn("###slot." + column, ImGuiTableColumnFlags.WidthFixed, size.X);
                for (var slot = 0; slot < cellCount; slot++)
                {
                    ImGui.TableNextColumn();
                    ImGui.PushID(slot);
                    try
                    {
                        drawCell(slot);
                    }
                    finally
                    {
                        ImGui.PopID();
                    }
                }
            }
            finally
            {
                ImGui.EndTable();
            }
        }
        finally
        {
            ImGui.PopID();
        }
    }
    private void DrawCrystalContainers(IEnumerable<StorageContainer> containers, CrystalGrid grid)
    {
        foreach (var container in containers)
        {
            ImGui.PushID((int)container.Container);
            try
            {
                ImGui.TextUnformatted(StorageContainerLabel(container.Container));
                if (container.Capacity == 18)
                {
                    var cells = container.Layout();
                    grid.Draw(index => DrawStorageCell(container, cells[index], index, grid.SlotSize));
                }
            }
            finally
            {
                ImGui.PopID();
            }
        }
    }

    private unsafe string QualityMark(ItemKey item)
    {
        if (!item.IsHQ)
            return "";
        // U+E03C 是游戏HQ标记；宿主当前字体没有实际字形时明确退回文本HQ。
        var glyph = ImGui.GetFont().FindGlyphNoFallback(HqGlyph);
        return glyph != null && glyph->Visible != 0 ? "\uE03C" : "HQ";
    }

    private void DrawItemContextMenu(ItemFact? fact, ItemKey key, bool includeInspect = false, uint recipeId = 0)
    {
        if (!ImGui.BeginPopupContextItem("item.context", ImGuiPopupFlags.MouseButtonRight))
            return;
        try
        {
            // 轻量列表只持有ID和名称，菜单实际打开时才按需解析完整详情。
            fact ??= state.Game.FindItem(key.ItemId);
            if (fact is not null)
                DrawItemMenuEntries(fact, key, includeInspect, chooseQuality: false, recipeId: recipeId);
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    private void DrawItemMenuEntries(ItemFact fact, ItemKey key, bool includeInspect, bool chooseQuality, uint recipeId = 0)
    {
        if (ImGui.MenuItem(T("info.copyName")))
        {
            // 显示名可能附有HQ标记；复制始终只写静态物品纯名称。
            ImGui.SetClipboardText(fact.Name);
            state.NoticeKey = "info.nameCopied";
            state.Trace.Event("ui.item.copyName", $"itemId={key.ItemId}");
        }
        var qualityActions = chooseQuality && fact.CanHq;
        NotebookActions.Menu(state, fact.Id, recipeId);
        ItemExternalReferenceMenu.Draw(state, fact.Id);
        if (state.CanSearchRecipesForItem(fact.Id) && ImGui.MenuItem(T("info.findRelatedRecipes")))
            OpenRelatedRecipes(fact);
        if (qualityActions)
        {
            ItemTagContextMenu.DrawQualities(state, fact.Id, ref contextTagName, OpenContextTagFilter);
            foreach (var hq in new[] { false, true })
            {
                if (!ImGui.BeginMenu(hq ? "HQ" : "NQ"))
                    continue;
                try
                {
                    Actions(new(key.ItemId, hq));
                }
                finally
                {
                    ImGui.EndMenu();
                }
            }
        }
        else
            Actions(key);

        void Actions(ItemKey identity)
        {
            RetainerWithdrawalActions.Menu(state, identity);
            if (includeInspect && ImGui.MenuItem(T("info.inspect")))
                OpenItemInformation(fact, identity.IsHQ);
            if (state.HasKnownVendorSource(identity) && ImGui.MenuItem(T("info.findVendorLocations")))
                OpenVendorLocations(fact, identity);
            var linkKey = identity.IsHQ ? "info.itemLinkHq" : "info.itemLinkNq";
            if (ImGui.MenuItem(T(linkKey), false, state.CanPrintItemLink && (!identity.IsHQ || fact.CanHq)))
                state.RequestItemLink(identity);
            if (!qualityActions)
                ItemTagContextMenu.Draw(state, identity, ref contextTagName, OpenContextTagFilter);
            if (ImGui.MenuItem(T("browse.filterThisItem")) && state.ApplyItemFilter(identity))
                ShowFilteredItems();
            if (ImGui.MenuItem(T("info.findHeld")))
                FindHeldItem(identity);
        }
    }

    private void OpenContextTagFilter(Guid tagId)
    {
        if (!state.ApplyTagFilter(tagId, includeMissing: true))
            return;
        ShowFilteredItems();
    }

    public void ShowFilteredItems()
    {
        selectedSavedFilter = activeSavedFilter = null;
        showSlotView = false;
    }

    private void FindHeldItem(ItemKey key)
    {
        // 仅查当前角色及其所属来源，不跨角色或账号；品质与库存身份完全一致。
        state.FindHeldItem(key);
        showSlotView = true;
    }

    private void DrawStorageCell(StorageContainer container, StorageSlot? cell, int index, Vector2 size)
    {
        var key = cell?.Item;
        StorageMatchTarget? matchTarget = key is { } matchKey ? new(container.Source, container.Owner, matchKey, container.Container, index,
            PositionKind: container.PositionKind) : null;
        var matched = key.HasValue && !cell!.Excluded && !state.ItemsBusy && !state.ItemBrowseFailed && state.ItemResults.MatchingItems.Contains(key.Value);
        var focused = locatedSlot is { } target && target.Source == container.Source && target.Owner == container.Owner
            && target.Container == container.Container && target.Slot == index && target.PositionKind == container.PositionKind
            && target.Item == key;
        var navigationFocused = matchTarget is not null && storageMatches.Current == matchTarget;
        var selected = key.HasValue && state.ItemPage.SelectedKey == key.Value;
        var position = ImGui.GetCursorScreenPos();
        using (var style = Theme.Button(false, focused || navigationFocused || selected))
        {
            if (ImGui.Button("###slot", size) && key is { } itemKey && !cell!.Excluded)
            {
                var fact = state.Game.FindItem(itemKey.ItemId);
                if (fact is not null)
                {
                    var wasOpen = state.ItemInformation.IsOpen;
                    state.SelectItem(fact, itemKey.IsHQ);
                    if (!wasOpen && CanAttachInformation)
                        Information?.Attach();
                }
            }
        }
        var hovered = ImGui.IsItemHovered();
        if (key is { } contextKey && state.Game.FindItem(contextKey.ItemId) is { } contextFact)
            DrawItemContextMenu(contextFact, contextKey);
        if (key is { } item)
            DrawInventoryItemIcon(item, cell!.Quantity, matched, position, size);
        else if (cell is null)
            ImGui.GetWindowDrawList().AddText(position + new Vector2(15, 10), ImGui.ColorConvertFloat4ToU32(Theme.Muted), "?");
        if (focused)
            ImGui.SetScrollHereY(0.5f);
        if (matchTarget is { } scrollTarget && storageMatches.Consume(scrollTarget))
            ImGui.SetScrollHereY(0.5f);
        if (navigationFocused)
            ImGui.GetWindowDrawList().AddRect(position, position + size, ImGui.ColorConvertFloat4ToU32(Theme.Accent), 0, ImDrawFlags.None, Theme.Space(2));
        if (!hovered || ImGui.IsPopupOpen("item.context"))
            return;
        var lines = new List<string>();
        if (key is { } tooltipKey)
        {
            if (cell!.Excluded)
                lines.Add(T("storage.excluded"));
        }
        else
            lines.Add(T(cell is null ? "storage.unknownSlot" : "storage.emptySlot"));
        lines.Add(StorageLabels.Cell(state, container.Source, container.Owner, container.Container, index, container.PositionKind));
        if (container.Quality != DataQuality.Fresh)
            lines.Add(T("ui.inventoryQuality." + container.Quality.ToString().ToLowerInvariant()));
        ItemTooltip.Show(state, textures, key is { } descriptionKey ? state.Game.FindItem(descriptionKey.ItemId) : null,
            string.Join("\n", lines), key?.IsHQ, slotQuantity: cell?.Quantity, slotIsCurrent: container.Source == "current");
    }

    private void DrawInventoryItemIcon(ItemKey item, long quantity, bool matched, Vector2 position, Vector2 size)
    {
        var draw = ImGui.GetWindowDrawList();
        var fact = state.Game.FindItem(item.ItemId);
        if (fact is not null)
            TryDrawItemIcon(fact.IconId, item.IsHQ, position + new Vector2(2), size - new Vector2(4));
        if (!matched)
            draw.AddRectFilled(position, position + size, ImGui.ColorConvertFloat4ToU32(new(0.05f, 0.06f, 0.07f, 0.68f)));
        var count = state.FormatCount(quantity);
        var countPosition = position + new Vector2(size.X - ImGui.CalcTextSize(count).X - 2, size.Y - ImGui.GetTextLineHeight());
        draw.AddText(countPosition + Vector2.One, 0xFF000000, count);
        draw.AddText(countPosition, ImGui.ColorConvertFloat4ToU32(Theme.Text), count);
        if (matched)
            draw.AddRect(position, position + size, ImGui.ColorConvertFloat4ToU32(Theme.Accent));
        if (item.IsHQ)
        {
            var mark = QualityMark(item);
            var markSize = ImGui.CalcTextSize(mark);
            var markPosition = position + new Vector2(2);
            draw.AddRectFilled(markPosition - Vector2.One, markPosition + markSize + Vector2.One,
                ImGui.ColorConvertFloat4ToU32(new(0.04f, 0.05f, 0.06f, 0.82f)));
            draw.AddText(markPosition, ImGui.ColorConvertFloat4ToU32(Theme.Text), mark);
        }
    }

    private bool TryDrawItemIcon(uint iconId, bool highQuality, Vector2 position, Vector2 size)
    {
        if (iconId == 0 || failedIcons.Contains(iconId))
            return false;
        try
        {
            var lookup = new GameIconLookup(iconId, highQuality);
            if (textures.TryGetFromGameIcon(lookup, out var shared) && shared.TryGetWrap(out var wrap, out _))
            {
                ImGui.GetWindowDrawList().AddImage(wrap.Handle, position, position + size);
                return true;
            }
        }
        catch (Exception ex)
        {
            failedIcons.Add(iconId);
            state.Trace.Fault("ui.inventory.icon", ex);
        }
        return false;
    }
}
