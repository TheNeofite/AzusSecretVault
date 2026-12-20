using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace AzusSecretVault.Viwi.Workshoppa;

/// <summary>Caches the workshop craft catalogue loaded from the game data.</summary>
internal sealed class WorkshoppaCache
{
    private IReadOnlyList<WorkshopCraft> _crafts = [];

    public WorkshoppaCache(IDataManager dataManager, IPluginLog pluginLog)
    {
        ArgumentNullException.ThrowIfNull(dataManager);
        ArgumentNullException.ThrowIfNull(pluginLog);

        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var itemMapping = dataManager.GetExcelSheet<CompanyCraftSupplyItem>()
                    .Where(x => x.RowId > 0)
                    .ToDictionary(x => x.RowId, x => x.Item.Value);

                var crafts = dataManager.GetExcelSheet<CompanyCraftSequence>()
                    .Where(x => x.RowId > 0)
                    .Select(x => new WorkshopCraft
                    {
                        WorkshopItemId = x.RowId,
                        ResultItem = x.ResultItem.RowId,
                        Name = x.ResultItem.Value.Name.ToString(),
                        IconId = x.ResultItem.Value.Icon,
                        Category = (WorkshopCraftCategory)x.CompanyCraftDraftCategory.RowId,
                        Type = x.CompanyCraftType.RowId,
                        Phases = x.CompanyCraftPart.Where(part => part.RowId != 0)
                            .SelectMany(part =>
                                part.Value.CompanyCraftProcess
                                    .Select(y => new WorkshopCraftPhase
                                    {
                                        Name = part.Value.CompanyCraftType.Value.Name.ToString(),
                                        Items = Enumerable.Range(0, y.Value.SupplyItem.Count)
                                            .Select(i => new
                                            {
                                                SupplyItem = y.Value.SupplyItem[i],
                                                SetsRequired = y.Value.SetsRequired[i],
                                                SetQuantity = y.Value.SetQuantity[i],
                                            })
                                            .Where(item => item.SupplyItem.RowId > 0)
                                            .Select(item => new WorkshopCraftItem
                                            {
                                                ItemId = itemMapping[item.SupplyItem.RowId].RowId,
                                                Name = itemMapping[item.SupplyItem.RowId].Name.ToString(),
                                                IconId = itemMapping[item.SupplyItem.RowId].Icon,
                                                SetQuantity = item.SetQuantity,
                                                SetsRequired = item.SetsRequired,
                                            })
                                            .ToList(),
                                    }))
                            .ToList(),
                    })
                    .ToList();

                Volatile.Write(ref _crafts, crafts);
            }
#pragma warning disable CA1031 // The background cache load must never escape into an unobserved task.
            catch (Exception e)
            {
                pluginLog.Error(e, "Workshoppa: unable to load the workshop craft cache.");
            }
#pragma warning restore CA1031
        });
    }

    public IReadOnlyList<WorkshopCraft> Crafts => Volatile.Read(ref _crafts);
}

/// <summary>Caches item icons for the workshop window.</summary>
internal sealed class WorkshoppaIconCache : IDisposable
{
    private readonly ITextureProvider _textureProvider;
    private readonly Dictionary<uint, Dalamud.Interface.Textures.ISharedImmediateTexture> _textures = [];

    public WorkshoppaIconCache(ITextureProvider textureProvider) => _textureProvider = textureProvider;

    public Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap? GetIcon(uint iconId)
    {
        if (!_textures.TryGetValue(iconId, out var texture))
        {
            texture = _textureProvider.GetFromGameIcon(new Dalamud.Interface.Textures.GameIconLookup(iconId));
            _textures[iconId] = texture;
        }

        return texture.TryGetWrap(out var wrap, out _) ? wrap : null;
    }

    public void Dispose() => _textures.Clear();
}

/// <summary>Game strings used to recognise the workshop menus and confirmations.</summary>
internal sealed class WorkshoppaGameStrings
{
    public WorkshoppaGameStrings(IDataManager dataManager, IPluginLog pluginLog)
    {
        ArgumentNullException.ThrowIfNull(dataManager);
        ArgumentNullException.ThrowIfNull(pluginLog);

        PurchaseItemForGil = dataManager.GetRegex<Addon>(3406, addon => addon.Text, pluginLog)
            ?? throw new InvalidOperationException("Workshoppa: could not resolve the gil purchase prompt.");
        PurchaseItemForCompanyCredits = dataManager.GetRegex<Addon>(3473, addon => addon.Text, pluginLog)
            ?? throw new InvalidOperationException("Workshoppa: could not resolve the company credit purchase prompt.");
        ViewCraftingLog = dataManager.GetString<WorkshopDialogue>("TEXT_CMNDEFCOMPANYMANUFACTORY_00150_MENU_CC_NOTE", pluginLog)
            ?? throw new InvalidOperationException("Workshoppa: could not resolve the crafting log menu entry.");
        TurnInHighQualityItem = dataManager.GetString<Addon>(102434, addon => addon.Text, pluginLog)
            ?? throw new InvalidOperationException("Workshoppa: could not resolve the high quality turn-in prompt.");
        ContributeItems = dataManager.GetRegex<Addon>(6652, addon => addon.Text, pluginLog)
            ?? throw new InvalidOperationException("Workshoppa: could not resolve the material contribution prompt.");
        RetrieveFinishedItem = dataManager.GetRegex<WorkshopDialogue>("TEXT_CMNDEFCOMPANYMANUFACTORY_00150_FINISH_CONF", pluginLog)
            ?? throw new InvalidOperationException("Workshoppa: could not resolve the product retrieval prompt.");
        DiscontinueItem = dataManager.GetRegex<WorkshopDialogue>("TEXT_CMNDEFCOMPANYMANUFACTORY_00150_SUBMENU_CC_BREAK_ALL_CONF", pluginLog)
            ?? throw new InvalidOperationException("Workshoppa: could not resolve the discontinue prompt.");
        WorkshopMenuExit = dataManager.GetString<WorkshopDialogue>("TEXT_CMNDEFCOMPANYMANUFACTORY_00150_MENU_EXIT", pluginLog)
            ?? throw new InvalidOperationException("Workshoppa: could not resolve the workshop menu exit entry.");
        ContributeMaterialsMenu = GetMenuPrefix(dataManager, "TEXT_CMNDEFCOMPANYMANUFACTORY_00150_MENU_CC_SUPPLY", pluginLog)
            ?? throw new InvalidOperationException("Workshoppa: could not resolve the contribute materials menu entry.");
        AdvancePhaseMenu = GetMenuPrefix(dataManager, "TEXT_CMNDEFCOMPANYMANUFACTORY_00150_MENU_CC_PROGRESS", pluginLog)
            ?? throw new InvalidOperationException("Workshoppa: could not resolve the advance phase menu entry.");
        CompleteConstructionMenu = GetMenuPrefix(dataManager, "TEXT_CMNDEFCOMPANYMANUFACTORY_00150_MENU_CC_LAST_PROGRESS", pluginLog)
            ?? throw new InvalidOperationException("Workshoppa: could not resolve the complete construction menu entry.");
        CollectProductMenu = GetMenuPrefix(dataManager, "TEXT_CMNDEFCOMPANYMANUFACTORY_00150_MENU_CC_GET_ITEM", pluginLog)
            ?? throw new InvalidOperationException("Workshoppa: could not resolve the collect product menu entry.");
    }

    public Regex PurchaseItemForGil { get; }
    public Regex PurchaseItemForCompanyCredits { get; }
    public string ViewCraftingLog { get; }
    public string TurnInHighQualityItem { get; }
    public Regex ContributeItems { get; }
    public Regex RetrieveFinishedItem { get; }
    public Regex DiscontinueItem { get; }
    public string WorkshopMenuExit { get; }
    public string ContributeMaterialsMenu { get; }
    public string AdvancePhaseMenu { get; }
    public string CompleteConstructionMenu { get; }
    public string CollectProductMenu { get; }

    /// <summary>
    /// The leading plain-text run of a menu entry. The game appends values such as the
    /// current quality, so only the stable prefix is used for matching.
    /// </summary>
    private static string? GetMenuPrefix(IDataManager dataManager, string key, IPluginLog pluginLog)
    {
        var text = dataManager.GetSeString<WorkshopDialogue>(key);
        if (text == null)
            return null;

        var builder = new System.Text.StringBuilder();
        var started = false;
        foreach (var payload in text.Value)
        {
            if (payload.Type == ReadOnlySePayloadType.Text)
            {
                started = true;
                builder.Append(payload.ToString());
            }
            else if (started)
            {
                break;
            }
        }

        var prefix = builder.ToString().TrimEnd();
        pluginLog.Verbose($"WorkshopDialogue.{key} => prefix '{prefix}'");
        return prefix.Length == 0 ? null : prefix;
    }

    [Sheet("custom/001/CmnDefCompanyManufactory_00150")]
    [SuppressMessage("Performance", "CA1812")]
    private readonly struct WorkshopDialogue(ExcelPage page, uint offset, uint row)
        : IQuestDialogueText, IExcelRow<WorkshopDialogue>
    {
        public uint RowId => row;
        public ExcelPage ExcelPage => page;
        public uint RowOffset => offset;

        public ReadOnlySeString Key => page.ReadString(offset, offset);
        public ReadOnlySeString Value => page.ReadString(offset + 4, offset);

        static WorkshopDialogue IExcelRow<WorkshopDialogue>.Create(ExcelPage page, uint offset, uint row)
            => new(page, offset, row);
    }
}

/// <summary>Resolves workshop materials into their full crafting tree.</summary>
internal sealed class WorkshoppaRecipeTree
{
    private readonly IDataManager _dataManager;
    private readonly IPluginLog _pluginLog;
    private readonly IReadOnlyList<uint> _shopItemsOnly;

    public WorkshoppaRecipeTree(IDataManager dataManager, IPluginLog pluginLog)
    {
        _dataManager = dataManager;
        _pluginLog = pluginLog;

        // Probably incomplete: different housing districts have different shop types.
        var shopVendorIds = new uint[]
        {
            262461, // Purchase Items (Lumber, Metal, Stone, Bone, Leather)
            262462, // Purchase Items (Cloth, Reagents)
            262463, // Purchase Items (Gardening, Dyes)
            262471, // Purchase Items (Catalysts)
            262472, // Purchase (Cooking Ingredients)

            262692, // Amalj'aa
            262422, // Housing District Merchant
            262211, // Z'ranmaia, upper decks
        };

        _shopItemsOnly = dataManager.GetSubrowExcelSheet<GilShopItem>()
            .Flatten()
            .Where(x => shopVendorIds.Contains(x.RowId))
            .Select(x => x.Item.RowId)
            .Where(x => x > 0)
            .Distinct()
            .ToList();
    }

    public IReadOnlyList<Ingredient> ResolveRecipes(IReadOnlyList<Ingredient> materials)
    {
        ArgumentNullException.ThrowIfNull(materials);

        var limit = 10;
        var nextStep = ExtendWithAmountCrafted(materials);
        var completeList = new List<RecipeInfo>(nextStep);
        while (--limit > 0 && nextStep.Any(x => x.Type == Ingredient.EType.Craftable))
        {
            nextStep = GetIngredients(nextStep);
            completeList.AddRange(nextStep);
        }

        var grouped = completeList.GroupBy(x => x.ItemId)
            .Select(x => new RecipeInfo
            {
                ItemId = x.Key,
                Name = x.First().Name,
                TotalQuantity = x.Sum(y => y.TotalQuantity),
                Type = x.First().Type,
                DependsOn = x.First().DependsOn,
                AmountCrafted = x.First().AmountCrafted,
            })
            .ToList();

        // If a recipe yields several items, divide the gathered amount by it.
        foreach (var ingredient in grouped.Where(x => x is { AmountCrafted: > 1 }))
        {
            foreach (var part in grouped.Where(x => ingredient.DependsOn.Contains(x.ItemId)))
            {
                var unmodifiedQuantity = part.TotalQuantity;
                var roundedQuantity = (int)((unmodifiedQuantity + ingredient.AmountCrafted - 1) / ingredient.AmountCrafted);
                part.TotalQuantity = part.TotalQuantity - unmodifiedQuantity + roundedQuantity;
            }
        }

        // Figure out the correct order for items to be crafted.
        foreach (var item in grouped.Where(x => x.Type == Ingredient.EType.ShopItem))
            item.DependsOn.Clear();

        var sortedList = new List<RecipeInfo>();
        while (sortedList.Count < grouped.Count)
        {
            var canBeCrafted = grouped.Where(x =>
                    !sortedList.Contains(x) && x.DependsOn.All(y => sortedList.Any(z => y == z.ItemId)))
                .ToList();
            if (canBeCrafted.Count == 0)
            {
                _pluginLog.Warning("Workshoppa: unable to sort the resolved recipe tree.");
                return sortedList.Cast<Ingredient>().ToList();
            }

            sortedList.AddRange(canBeCrafted.OrderBy(x => x.Name));
        }

        return sortedList.Cast<Ingredient>().ToList();
    }

    private List<RecipeInfo> GetIngredients(List<RecipeInfo> materials)
    {
        List<RecipeInfo> ingredients = [];
        foreach (var material in materials.Where(x => x.Type == Ingredient.EType.Craftable))
        {
            var recipe = GetFirstRecipeForItem(material.ItemId);
            if (recipe == null)
                continue;

            for (var i = 0; i < 8; ++i)
            {
                var ingredient = recipe.Value.Ingredient[i];
                if (!ingredient.IsValid || ingredient.RowId == 0)
                    continue;

                var item = ingredient.Value;
                if (!IsValidItem(item.RowId))
                    continue;

                var ingredientRecipe = GetFirstRecipeForItem(ingredient.RowId);

                ingredients.Add(new RecipeInfo
                {
                    ItemId = ingredient.RowId,
                    Name = item.Name.ToString(),
                    TotalQuantity = material.TotalQuantity * recipe.Value.AmountIngredient[i],
                    Type =
                        _shopItemsOnly.Contains(ingredient.RowId) ? Ingredient.EType.ShopItem :
                        ingredientRecipe != null ? Ingredient.EType.Craftable :
                        GetGatheringItem(ingredient.RowId) != null ? Ingredient.EType.Gatherable :
                        GetVentureItem(ingredient.RowId) != null ? Ingredient.EType.Gatherable :
                        Ingredient.EType.Other,
                    AmountCrafted = ingredientRecipe?.AmountResult ?? 1,
                    DependsOn = ingredientRecipe?.Ingredient.Where(x => x.IsValid && IsValidItem(x.RowId))
                                    .Select(x => x.RowId)
                                    .ToList()
                                ?? [],
                });
            }
        }

        return ingredients;
    }

    private List<RecipeInfo> ExtendWithAmountCrafted(IEnumerable<Ingredient> materials)
    {
        return materials.Select(x => new
            {
                Ingredient = x,
                Recipe = GetFirstRecipeForItem(x.ItemId),
            })
            .Where(x => x.Recipe != null)
            .Select(x => new RecipeInfo
            {
                ItemId = x.Ingredient.ItemId,
                Name = x.Ingredient.Name,
                TotalQuantity = x.Ingredient.TotalQuantity,
                Type = _shopItemsOnly.Contains(x.Ingredient.ItemId) ? Ingredient.EType.ShopItem : x.Ingredient.Type,
                AmountCrafted = x.Recipe!.Value.AmountResult,
                DependsOn = x.Recipe.Value.Ingredient.Where(y => y.IsValid && IsValidItem(y.RowId))
                    .Select(y => y.RowId)
                    .ToList(),
            })
            .ToList();
    }

    private Recipe? GetFirstRecipeForItem(uint itemId)
    {
        var sheet = _dataManager.GetExcelSheet<Recipe>();
        if (sheet == null)
            return null;

        var recipe = sheet.FirstOrDefault(x => x.RowId > 0 && x.ItemResult.RowId == itemId);
        return recipe.RowId > 0 ? recipe : null;
    }

    private GatheringItem? GetGatheringItem(uint itemId)
        => _dataManager.GetExcelSheet<GatheringItem>().FirstOrDefault(x => x.RowId > 0 && x.Item.RowId == itemId);

    private RetainerTaskNormal? GetVentureItem(uint itemId)
        => _dataManager.GetExcelSheet<RetainerTaskNormal>().FirstOrDefault(x => x.RowId > 0 && x.Item.RowId == itemId);

    private static bool IsValidItem(uint itemId) => itemId > 19 && itemId != uint.MaxValue;

    private sealed class RecipeInfo : Ingredient
    {
        public required uint AmountCrafted { get; init; }
        public required List<uint> DependsOn { get; init; }
    }
}

// ---------------------------------------------------------------------------------------------
// Excel helpers (adapted from VIWI's DataManagerExtensions and AtkValueExtensions).
// ---------------------------------------------------------------------------------------------

internal interface IQuestDialogueText
{
    ReadOnlySeString Key { get; }
    ReadOnlySeString Value { get; }
}

internal static class WorkshoppaExcelExtensions
{
    public static ReadOnlySeString? GetSeString<T>(this IDataManager dataManager, string key)
        where T : struct, IQuestDialogueText, IExcelRow<T>
    {
        ArgumentNullException.ThrowIfNull(dataManager);

        return dataManager.GetExcelSheet<T>()
            .Cast<T?>()
            .SingleOrDefault(x => x!.Value.Key == key)
            ?.Value;
    }

    public static string? GetString<T>(this IDataManager dataManager, string key, IPluginLog? pluginLog)
        where T : struct, IQuestDialogueText, IExcelRow<T>
    {
        var text = GetSeString<T>(dataManager, key)?.WithCertainMacroCodeReplacements();
        pluginLog?.Verbose($"{typeof(T).Name}.{key} => {text}");
        return text;
    }

    public static Regex? GetRegex<T>(this IDataManager dataManager, string key, IPluginLog? pluginLog)
        where T : struct, IQuestDialogueText, IExcelRow<T>
    {
        var text = GetSeString<T>(dataManager, key);
        if (text == null)
            return null;

        var regex = text.Value.ToRegex();
        pluginLog?.Verbose($"{typeof(T).Name}.{key} => /{regex}/");
        return regex;
    }

    public static ReadOnlySeString? GetSeString<T>(this IDataManager dataManager, uint rowId, Func<T, ReadOnlySeString?> mapper)
        where T : struct, IExcelRow<T>
    {
        ArgumentNullException.ThrowIfNull(dataManager);
        ArgumentNullException.ThrowIfNull(mapper);

        var row = dataManager.GetExcelSheet<T>().GetRowOrDefault(rowId);
        return row == null ? null : mapper(row.Value);
    }

    public static string? GetString<T>(this IDataManager dataManager, uint rowId, Func<T, ReadOnlySeString?> mapper,
        IPluginLog? pluginLog = null)
        where T : struct, IExcelRow<T>
    {
        var text = GetSeString(dataManager, rowId, mapper)?.WithCertainMacroCodeReplacements();
        pluginLog?.Verbose($"{typeof(T).Name}.{rowId} => {text}");
        return text;
    }

    public static Regex? GetRegex<T>(this IDataManager dataManager, uint rowId, Func<T, ReadOnlySeString?> mapper,
        IPluginLog? pluginLog = null)
        where T : struct, IExcelRow<T>
    {
        var text = GetSeString(dataManager, rowId, mapper);
        if (text == null)
            return null;

        var regex = text.Value.ToRegex();
        pluginLog?.Verbose($"{typeof(T).Name}.{rowId} => /{regex}/");
        return regex;
    }

    public static Regex ToRegex(this ReadOnlySeString text)
        => new(string.Join("", text.Select(payload =>
            payload.Type == ReadOnlySePayloadType.Text ? Regex.Escape(payload.ToString()) : "(.*)")));

    public static string WithCertainMacroCodeReplacements(this ReadOnlySeString text)
        => string.Join("", text.Select(payload => payload.Type switch
        {
            ReadOnlySePayloadType.Text => payload.ToString(),
            ReadOnlySePayloadType.Macro => payload.MacroCode switch
            {
                MacroCode.NewLine => string.Empty,
                MacroCode.NonBreakingSpace => " ",
                MacroCode.Hyphen => "-",
                MacroCode.SoftHyphen => string.Empty,
                _ => payload.ToString(),
            },
            _ => payload.ToString(),
        }));

    public static unsafe string? ReadAtkString(this AtkValue atkValue)
    {
        if (atkValue.Type == AtkValueType.Undefined)
            return null;

        return atkValue.String.HasValue
            ? Dalamud.Memory.MemoryHelper.ReadSeStringNullTerminated((nint)atkValue.String.Value)
                .WithCertainMacroCodeReplacements()
            : null;
    }

    public static string WithCertainMacroCodeReplacements(this Dalamud.Game.Text.SeStringHandling.SeString? text)
    {
        if (text == null)
            return string.Empty;

        // Dalamud does not know every payload type that Lumina does, so re-read the encoded string.
        return new ReadOnlySeString(text.Encode()).WithCertainMacroCodeReplacements();
    }
}
