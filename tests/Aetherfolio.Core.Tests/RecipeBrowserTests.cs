using Aetherfolio.Core;

static class RecipeBrowserTests
{
    private static readonly RecipeBrowserRow[] Rows =
    [
        new(101, new(1001), "铜矿", 0, "刻木匠", 1, null, GoalProgress.Incomplete, RecipeKind.Standard, true, true),
        new(102, new(1002), "白铜锭", 1, "锻铁匠", 30, 20, GoalProgress.Complete, RecipeKind.Standard, true),
        new(103, new(1003), "皇家香料", 7, "烹调师", 70, null, GoalProgress.Locked, RecipeKind.Standard, true),
        new(104, new(1004), "收藏品药剂", 6, "炼金术士", 80, null, GoalProgress.Unknown, RecipeKind.Collectable, false, IsSpecial: true),
        new(105, new(1005), "星尘秘药", 6, "炼金术士", 90, 710, GoalProgress.Unknown, RecipeKind.Master, false, IsSpecial: true),
        new(106, new(1006), "青铜扣", 2, "铸甲匠", 10, null, GoalProgress.Incomplete, RecipeKind.Standard, true,
            Tags: ["gear"])
    ];

    public static void Register(Action<string, Action> test)
    {
        test("Recipe browser defaults to native level-based and master sections while retaining unresolved categories", () =>
        {
            var special = Rows[0] with
            {
                RecipeId = 200,
                NotebookCategory = RecipeNotebookCategory.Special
            };
            var secondary = Rows[0] with
            {
                RecipeId = 201,
                Kind = RecipeKind.Secondary,
                IsSpecial = true,
                NotebookCategory = RecipeNotebookCategory.LevelBased
            };
            var master = Rows[4] with
            {
                NotebookCategory = RecipeNotebookCategory.Master
            };
            var unknown = Rows[0] with
            {
                RecipeId = 202,
                NotebookCategory = RecipeNotebookCategory.Unknown
            };
            var rows = Rows.Concat([special, secondary, master, unknown]).ToArray();
            var query = new RecipeBrowserQuery(Progress: RecipeProgressFilter.Any);

            var ordinary = RecipeBrowser.Query(rows, query).Rows;
            Check(ordinary.Count == rows.Length - 1);
            Check(ordinary.Any(x => x.Kind == RecipeKind.Master)
                && ordinary.Any(x => x.Kind == RecipeKind.Collectable)
                && ordinary.Any(x => x.RecipeId == secondary.RecipeId));
            Check(ordinary.All(x => x.NotebookCategory != RecipeNotebookCategory.Special));
            Check(RecipeBrowser.Query(rows, query with
            {
                Notebook = RecipeNotebookFilter.All
            }).Total == rows.Length);
            Check(RecipeBrowser.Query(rows, query with
            {
                Notebook = RecipeNotebookFilter.Special
            }).Rows.Single() == special);
            Check(RecipeBrowser.Query(rows, query with
            {
                Notebook = RecipeNotebookFilter.Master
            }).Rows.Single() == master);
            Check(RecipeBrowser.Query(rows, query with
            {
                Notebook = RecipeNotebookFilter.LevelBased
            }).Rows.Single() == secondary);
        });
        test("Special recipe categories include their children and intersect job and progress without leaking unrelated rows", () =>
        {
            var furniture = Rows[0] with
            {
                NotebookCategory = RecipeNotebookCategory.Special,
                SpecialSection = new(2, 1045)
            };
            var rows = new[]
            {
                furniture,
                furniture with { RecipeId = 201, CraftType = 1 },
                furniture with { RecipeId = 202, Progress = GoalProgress.Complete },
                furniture with { RecipeId = 203, SpecialSection = new(2, 1046) },
                furniture with { RecipeId = 204, SpecialSection = new(7, 1025) },
                furniture with { RecipeId = 205, SpecialSection = null },
                furniture with { RecipeId = 206, NotebookCategory = RecipeNotebookCategory.Master }
            };
            var query = new RecipeBrowserQuery(Progress: RecipeProgressFilter.Any, Notebook: RecipeNotebookFilter.Special);
            Check(RecipeBrowser.Query(rows, query).Total == 6);
            var category = query with
            {
                SpecialSection = new(2)
            };
            Check(RecipeBrowser.Query(rows, category).Total == 4);
            var division = category with
            {
                SpecialSection = new(2, 1045)
            };
            Check(RecipeBrowser.Query(rows, division).Total == 3);
            Check(RecipeBrowser.Query(rows, division with
            {
                CraftTypes = new HashSet<uint> { 0 },
                Progress = RecipeProgressFilter.Craftable
            }).Rows.Single() == furniture);
            Check(RecipeBrowser.Query(rows, division with
            {
                SpecialSection = new(7, 1045)
            }).Total == 0);
            Check(RecipeBrowser.Query(rows, division with
            {
                Notebook = RecipeNotebookFilter.All
            }).Total == rows.Length);
        });
        test("Recipe native section filter intersects exact product jobs and completion filters", () =>
        {
            var rows = new[]
            {
                Rows[0] with { NotebookCategory = RecipeNotebookCategory.Special },
                Rows[0] with { RecipeId = 201, CraftType = 1, NotebookCategory = RecipeNotebookCategory.Special },
                Rows[0] with { RecipeId = 202, Progress = GoalProgress.Complete, NotebookCategory = RecipeNotebookCategory.Special },
                Rows[0] with { RecipeId = 203, Output = new(1002), NotebookCategory = RecipeNotebookCategory.Special }
            };
            var query = new RecipeBrowserQuery(CraftTypes: new HashSet<uint> { 0 },
                Progress: RecipeProgressFilter.Craftable, IncludeUnknown: false,
                OutputItems: new HashSet<uint> { 1001 });
            Check(RecipeBrowser.Query(rows, query).Total == 0);
            Check(RecipeBrowser.Query(rows, query with
            {
                Notebook = RecipeNotebookFilter.Special
            }).Rows.Single().RecipeId == 101);
        });
        test("Recipe output type intersects jobs, level, progress, tags and text including unknown rows", () =>
        {
            var material = new ItemTypeFacts(new(9, "金属", 6, 1, 0, ""), false);
            var gear = new ItemTypeFacts(new(10, "武器", 1, 1, 0, ""), true);
            var rows = new[]
            {
                Rows[0] with { OutputType = material },
                Rows[1] with { OutputType = material, Progress = GoalProgress.Incomplete, Tags = ["原料"] },
                Rows[4] with { OutputType = gear, Tags = ["原料"] },
                Rows[4] with { RecipeId = 205, OutputType = material, Tags = ["原料"] }
            };
            var query = new RecipeBrowserQuery(OutputType: new(Group: 6), MinLevel: 20, MaxLevel: 90,
                CraftTypes: new HashSet<uint> { 1, 6 }, Tag: "原料", Text: "白铜|秘药", UseRegex: true);
            Check(RecipeBrowser.Query(rows, query).Rows.Select(x => x.RecipeId).SequenceEqual([102U, 205U]));
            Check(RecipeBrowser.Query(rows, query with
            {
                IncludeUnknown = false
            }).Rows.Single().RecipeId == 102);
            Check(RecipeBrowser.Query(rows, query with
            {
                OutputType = new(Category: "武器")
            }).Rows.Single().RecipeId == 105);
            Check(RecipeBrowser.Query(rows, query with
            {
                OutputItems = new HashSet<uint> { 1002 }
            }).Rows.Single().RecipeId == 102);
            Check(RecipeBrowser.Query(rows, query with
            {
                MaxLevel = 29
            }).Total == 0);
            Check(RecipeBrowser.Query(rows, query with
            {
                CraftTypes = new HashSet<uint>()
            }).Total == 0);
        });
        test("Shared item type matching keeps native subtypes separate and missing facts unknown", () =>
        {
            var category = new GameItemCategory(8, "木材", 6, 1, 0, "");
            var row = Rows[0] with
            {
                OutputType = new(category, false)
            };
            Check(new ItemTypeFilter(6, "木材").Matches("木材", category, false));
            Check(!new ItemTypeFilter(5, "木材").Matches("木材", category, false));
            Check(RecipeBrowser.Query([row], new(OutputType: new(6, "木材"))).Total == 1);
            Check(RecipeBrowser.Query([row], new(OutputType: new(6, "金属"))).Total == 0);
            Check(RecipeBrowser.Query([row], new(OutputType: new(Equippable: false))).Total == 1);
            Check(RecipeBrowser.Query([row], new(OutputType: new(Equippable: true))).Total == 0);
            Check(RecipeBrowser.Query([Rows[0]], new(OutputType: new())).Total == 1);
            Check(RecipeBrowser.Query([Rows[0]], new(OutputType: new(Equippable: false))).Total == 0);
            Check(RecipeBrowser.Query([Rows[0]], new(OutputType: new(6))).Total == 0);
        });
        test("Completed recipes outside first-craft planning are excluded from craftable even when unknown is included", () =>
        {
            var completed = Rows[0] with
            {
                RecipeId = 1018,
                Progress = GoalProgress.Complete,
                IsSelectable = false,
                IsSpecial = true
            };
            var incomplete = completed with
            {
                RecipeId = 1034,
                Progress = GoalProgress.Incomplete
            };
            var unknown = completed with
            {
                RecipeId = 1035,
                Progress = GoalProgress.Unknown
            };
            var result = RecipeBrowser.Query([completed, incomplete, unknown], new(Progress: RecipeProgressFilter.Craftable, IncludeUnknown: true));
            Check(result.Rows.Select(x => x.RecipeId).ToHashSet().SetEquals([1034u, 1035u]));
            Check(!result.Rows.Any(x => x.IsSelectable));
            Check(RecipeBrowser.Query([completed], new(Progress: RecipeProgressFilter.Complete)).Rows.Single().RecipeId == 1018);
        });
        test("Recipe browser separates uncrafted, craftable, completed and unknown states", () =>
        {
            var uncrafted = RecipeBrowser.Query(Rows, new(IncludeUnknown: false)).Rows.Select(x => x.RecipeId).ToArray();
            Check(uncrafted.SequenceEqual([101U, 106U, 103U]));
            Check(RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Craftable, IncludeUnknown: false)).Rows.Select(x => x.RecipeId).SequenceEqual([101U, 106U]));
            Check(RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Complete, IncludeUnknown: false)).Rows.Single().RecipeId == 102);
            Check(RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Unknown)).Total == 2);
            Check(RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Any)).Total == 6);
            var allCraftJobs = RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Any, CraftTypes: new HashSet<uint> { 2 }));
            Check(allCraftJobs.Rows.Single().RecipeId == 106 && allCraftJobs.Rows[0].IsSelectable);
            Check(RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Any, Tag: "GEAR")).Rows.Single().RecipeId == 106);
            Check(RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Any, Kind: RecipeKind.Collectable)).Total == 1);
            Check(RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Uncrafted, Kind: RecipeKind.Collectable, IncludeUnknown: false)).Total == 0);
            Check(RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Unknown, Kind: RecipeKind.Collectable, IncludeUnknown: true)).Total == 1);
            Check(RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Any, Kind: RecipeKind.Master,
                OutputItems: new HashSet<uint> { 1005 }, IncludeUnknown: true)).Total == 1);
        });

        test("Unknown recipes accompany uncrafted candidates but never completed results", () =>
        {
            var unknownOrdinary = Rows[0] with
            {
                RecipeId = 107,
                Progress = GoalProgress.Unknown
            };
            var rows = Rows.Append(unknownOrdinary).ToArray();
            var defaults = RecipeBrowser.Query(rows, new());
            Check(defaults.Rows.Select(x => x.RecipeId).ToHashSet().SetEquals([101U, 103U, 104U, 105U, 106U, 107U]));
            Check(defaults.Rows.Where(x => x.Progress == GoalProgress.Unknown).All(x => !RecipeTargetSelection.CanSelect(x)));
            Check(RecipeTargetSelection.Apply(defaults.Rows, new HashSet<uint>(), true).SetEquals([101U, 106U]));
            var complete = new RecipeBrowserQuery(Progress: RecipeProgressFilter.Complete);
            Check(RecipeBrowser.Query(rows, complete).Rows.Single().RecipeId == 102);
            Check(RecipeBrowser.Query(rows, complete with
            {
                IncludeUnknown = false
            }).Rows.Single().RecipeId == 102);
            Check(RecipeBrowser.Query(rows, new(Progress: RecipeProgressFilter.Any, IncludeUnknown: false)).Total == 4);
            Check(RecipeBrowser.Query(rows, new(Progress: RecipeProgressFilter.Unknown, IncludeUnknown: false)).Total == 3);
        });
        test("Every recipe status filter keeps exact known states despite a restored include-unknown preference", () =>
        {
            foreach (var includeUnknown in new[] { false, true })
            {
                foreach (var filter in Enum.GetValues<RecipeProgressFilter>())
                {
                    var query = new RecipeBrowserQuery(Progress: filter, IncludeUnknown: includeUnknown);
                    var result = RecipeBrowser.Query(Rows, query).Rows;
                    var expectedUnknown = filter == RecipeProgressFilter.Unknown
                        || includeUnknown && filter is RecipeProgressFilter.Any
                            or RecipeProgressFilter.Uncrafted or RecipeProgressFilter.Craftable;
                    Check(result.Any(row => row.Progress == GoalProgress.Unknown) == expectedUnknown);
                    if (filter == RecipeProgressFilter.Complete)
                        Check(result.Count == 1 && result.All(row => row.Progress == GoalProgress.Complete));
                    if (filter == RecipeProgressFilter.Locked)
                        Check(result.Count == 1 && result.All(row => row.Progress == GoalProgress.Locked));
                    if (filter == RecipeProgressFilter.Unknown)
                        Check(result.Count == 2 && result.All(row => row.Progress == GoalProgress.Unknown));
                }
            }
        });
        test("Unknown inclusion still intersects jobs levels kinds tags output IDs and regular expressions", () =>
        {
            var query = new RecipeBrowserQuery(CraftTypes: new HashSet<uint> { 6 }, MinLevel: 85, MaxLevel: 100,
                Text: "^星尘", UseRegex: true, Kind: RecipeKind.Master, OutputItems: new HashSet<uint> { 1005 });
            Check(RecipeBrowser.Query(Rows, query).Rows.Single().RecipeId == 105);
            Check(RecipeBrowser.Query(Rows, query with
            {
                IncludeUnknown = false
            }).Total == 0);
            Check(RecipeBrowser.Query(Rows, query with
            {
                CraftTypes = new HashSet<uint> { 0 }
            }).Total == 0);
            Check(RecipeBrowser.Query(Rows, query with
            {
                Tag = "gear"
            }).Total == 0);
            Check(RecipeBrowser.Query(Rows, query with
            {
                MaxLevel = 89
            }).Total == 0);
        });

        test("Recipe browser combines craft job, recipe level and multiword search", () =>
        {
            var result = RecipeBrowser.Query(Rows, new(Text: "白 铜", CraftTypes: new HashSet<uint> { 1 },
                MinLevel: 20, MaxLevel: 40, Progress: RecipeProgressFilter.Any));
            Check(result.Total == 1 && result.Rows[0].RecipeId == 102);
            Check(RecipeBrowser.Query(Rows, new(Text: "1005", Progress: RecipeProgressFilter.Any, IncludeUnknown: true)).Rows.Single().RecipeId == 105);
            Check(RecipeBrowser.Query(Rows, new(Text: "白铜", MinLevel: 31, Progress: RecipeProgressFilter.Any)).Total == 0);
        });

        test("Recipe text searches output names and IDs while craft jobs remain an explicit filter", () =>
        {
            foreach (var regex in new[] { false, true })
            {
                var query = new RecipeBrowserQuery(Text: "锻铁", UseRegex: regex, Progress: RecipeProgressFilter.Any);
                Check(RecipeBrowser.Query(Rows, query).Total == 0);
                Check(RecipeBrowser.Query(Rows, query with
                {
                    Text = "白铜",
                    CraftTypes = new HashSet<uint> { 1 }
                })
                    .Rows.Single().RecipeId == 102);
                Check(RecipeBrowser.Query(Rows, query with
                {
                    Text = "白铜",
                    CraftTypes = new HashSet<uint> { 0 }
                }).Total == 0);
                var namedOutput = Rows[0] with
                {
                    Name = "锻铁工具箱"
                };
                Check(RecipeBrowser.Query([namedOutput], query).Total == 1);
            }
        });

        test("Recipe browser supports standard .NET regular expressions and rejects unsafe input", () =>
        {
            var result = RecipeBrowser.Query(Rows, new(Text: "^(铜|白铜).+$", UseRegex: true, Progress: RecipeProgressFilter.Any));
            Check(result.Rows.Select(x => x.RecipeId).SequenceEqual([101U, 102U]));
            Throws<RecipeQueryException>(() => RecipeBrowser.Query(Rows, new(Text: "(", UseRegex: true)));
        });
        test("Recipe search reuses item pinyin for full, partial and wildcard readings", () =>
        {
            var indexedName = ItemNameSearchIndex.Build([new CatalogItem(9001, "灵银块", "材料", true)])[0].SearchName;
            var row = Rows[0] with
            {
                RecipeId = 9002,
                Output = new(9001),
                Name = "灵银块",
                SearchName = indexedName
            };
            var rows = new[] { row, Rows[1] };
            Check(RecipeBrowser.Query(rows, new(Text: "lyinkuai", Progress: RecipeProgressFilter.Any)).Rows.Single().RecipeId == 9002);
            Check(RecipeBrowser.Query(rows, new(Text: "yink", Progress: RecipeProgressFilter.Any)).Rows.Single().RecipeId == 9002);
            Check(RecipeBrowser.Query(rows, new(Text: "l*yinkuai", UseRegex: true, Progress: RecipeProgressFilter.Any)).Rows.Single().RecipeId == 9002);
            Check(RecipeBrowser.Query(rows, new(Text: "*yinkuai", UseRegex: true, Progress: RecipeProgressFilter.Any)).Rows.Single().RecipeId == 9002);
            Check(RecipeBrowser.Query(rows, new(Text: "yin kuai", Progress: RecipeProgressFilter.Any)).Rows.Single().RecipeId == 9002);
            var literal = row with
            {
                RecipeId = 9003,
                Output = new(9003),
                Name = "l*yinkuai",
                SearchName = null
            };
            Check(RecipeBrowser.Query([literal], new(Text: "l*yinkuai", Progress: RecipeProgressFilter.Any)).Rows.Single().RecipeId == 9003);
            Check(RecipeBrowser.Query(rows, new(Text: "^白铜", UseRegex: true, Progress: RecipeProgressFilter.Any)).Rows.Single().RecipeId == 102);
            Check(RecipeBrowser.Query(rows, new(Text: "9001", UseRegex: true, Progress: RecipeProgressFilter.Any)).Rows.Single().RecipeId == 9002);
        });
        test("Recipe numeric regex queries match exact recipe or output IDs without name substrings", () =>
        {
            RecipeBrowserRow[] rows = [Rows[0], Rows[1] with { Name = "101号配方" }, Rows[2] with { Output = new(101) }];
            var query = new RecipeBrowserQuery(Text: " 00101 ", UseRegex: true, Progress: RecipeProgressFilter.Any);
            Check(RecipeBrowser.Query(rows, query).Rows.Select(x => x.RecipeId).SequenceEqual([101U, 103U]));
            Check(RecipeBrowser.Query(rows, query with
            {
                Text = "1001"
            }).Rows.Single().RecipeId == 101);
            Check(RecipeBrowser.Query(rows, query with
            {
                Text = "10"
            }).Total == 0);
            Check(RecipeBrowser.Query(rows, query with
            {
                Text = "101号"
            }).Rows.Single().RecipeId == 102);
        });

        test("Recipe browser sorts deterministically and honors reversed order", () =>
        {
            var query = new RecipeBrowserQuery(Progress: RecipeProgressFilter.Any, Sort: RecipeSort.Name);
            var result = RecipeBrowser.Query(Rows, query);
            Check(result.Total == 6);
            var reversed = RecipeBrowser.Query(Rows, query with
            {
                ReverseSort = true
            });
            Check(reversed.Rows.Select(x => x.RecipeId).SequenceEqual(result.Rows.Reverse().Select(x => x.RecipeId)));
            var byItemLevel = RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Any, Sort: RecipeSort.ItemLevel));
            Check(byItemLevel.Rows.TakeLast(3).All(x => x.ItemLevel is null));
            var reversedItemLevel = RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Any,
                Sort: RecipeSort.ItemLevel, ReverseSort: true));
            Check(reversedItemLevel.Rows.Last().ItemLevel is null);
            var byName = RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Any, Sort: RecipeSort.Name));
            Check(byName.Rows.Select(x => x.Name).SequenceEqual(Rows.Select(x => x.Name).Order(StringComparer.OrdinalIgnoreCase)));
        });

        test("Recipe level range is independent of output item level and missing item level remains sortable", () =>
        {
            var filtered = RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Any, MinLevel: 1, MaxLevel: 20));
            Check(filtered.Rows.Select(x => x.RecipeId).SequenceEqual([101U, 106U]));
            Check(RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Any, IncludeUnknown: true,
                MinLevel: 90, MaxLevel: 90)).Rows.Single().RecipeId == 105);

            var byItemLevel = RecipeBrowser.Query(Rows, new(Progress: RecipeProgressFilter.Any, Sort: RecipeSort.ItemLevel));
            Check(byItemLevel.Rows[0].RecipeId == 105);
            Check(byItemLevel.Rows[1].RecipeId == 102);
            Check(byItemLevel.Rows.Skip(2).All(x => x.ItemLevel is null));
            Throws<RecipeQueryException>(() => RecipeBrowser.Query(Rows, new(MinLevel: 40, MaxLevel: 20)));
        });
        test("Multiple craft jobs intersect recipe level and text while empty job selection matches nothing", () =>
        {
            var query = new RecipeBrowserQuery(CraftTypes: new HashSet<uint> { 0, 2, 7 }, MinLevel: 5, MaxLevel: 70);
            Check(RecipeBrowser.Query(Rows, query).Rows.Select(x => x.RecipeId).SequenceEqual([106U, 103U]));
            Check(RecipeBrowser.Query(Rows, query with
            {
                CraftTypes = new HashSet<uint>()
            }).Total == 0);
            Check(RecipeBrowser.Query(Rows, query with
            {
                CraftTypes = null
            }).Total == 2);
            Check(RecipeBrowser.Query(Rows, query with
            {
                Text = "^(青铜|皇家)",
                UseRegex = true,
                MaxLevel = 10
            }).Rows.Single().RecipeId == 106);
        });
        test("Batch recipe targets cover all eight jobs and reject completed locked unknown and special additions", () =>
        {
            var ordinary = Enumerable.Range(0, 8).Select(job => Rows[0] with { RecipeId = (uint)(200 + job), CraftType = (uint)job }).ToArray();
            var excluded = new[] { Rows[1], Rows[2], Rows[3], Rows[4] };
            var original = new HashSet<uint> { 999 };
            var selected = RecipeTargetSelection.Apply(ordinary.Concat(excluded), original, true);
            Check(selected.SetEquals(ordinary.Select(x => x.RecipeId).Append(999U)) && original.SetEquals([999U]));
            Check(RecipeTargetSelection.Apply(ordinary, selected, true).SetEquals(selected));
        });
        test("Batch cancellation removes only filtered targets including rows that have become unavailable", () =>
        {
            var original = new HashSet<uint> { 101, 102, 104, 999 };
            var result = RecipeTargetSelection.Apply([Rows[0], Rows[1], Rows[3]], original, false);
            Check(result.SetEquals([999U]) && original.Count == 4);
            Check(RecipeTargetSelection.Apply([], original, true).SetEquals(original));
        });
        test("Recipe output index keeps one item linked to multiple recipes without scanning definitions", () =>
        {
            var index = RecipeOutputIndex.Create(Rows.Select(x => x.Output.ItemId).Append(1002U));
            Check(index.Contains(1002));
            Check(index.CountFor(1002) == 2);
            Check(!index.Contains(0) && !index.Contains(999999));
        });
    }

    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Recipe browser assertion failed.");
    }
    private static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception($"Expected {typeof(T).Name}.");
    }
}
