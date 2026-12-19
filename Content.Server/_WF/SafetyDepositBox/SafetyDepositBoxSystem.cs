using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Content.Server._NF.Bank;
using Content.Server._Triad.ContrabandPermit;
using Content.Server.Administration.Logs;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server.Hands.Systems;
using Content.Server.Popups;
using Content.Server.Preferences.Managers;
using Content.Shared._NF.Bank.Components;
using Content.Shared._Triad.ContrabandPermit;
using Content.Shared._Triad.Shipyard.Save.Contraband;
using Content.Shared._Triad.Storage;
using Content.Shared._WF.SafetyDepositBox.BUI;
using Content.Shared._WF.SafetyDepositBox.Components;
using Content.Shared._WF.SafetyDepositBox.Events;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Coordinates;
using Content.Shared.Database;
using Content.Shared.IdentityManagement;
using Content.Shared.Item;
using Content.Shared.Labels.Components;
using Content.Shared.Labels.EntitySystems;
using Content.Shared.Popups; // triad large warning popup on aborted deposits
using Content.Shared.Stacks; // triad deposit box diagnostics
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Timing;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Content.Server.Chat.Managers; // triad admin logging for lost items
using static Content.Shared.Administration.Notes.AdminMessageEuiState;

namespace Content.Server._WF.SafetyDepositBox;

public sealed partial class SafetyDepositBoxSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private BankSystem _bankSystem = default!;
    [Dependency] private UserInterfaceSystem _uiSystem = default!;
    [Dependency] private IAdminLogManager _adminLogger = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private TransformSystem _transform = default!;
    [Dependency] private IServerDbManager _dbManager = default!;
    [Dependency] private SharedStorageSystem _storage = default!;
    [Dependency] private ItemSlotsSystem _itemSlots = default!;
    [Dependency] private SharedLabelSystem _label = default!;
    [Dependency] private IServerPreferencesManager _prefsManager = default!;
    [Dependency] private GameTicker _gameTicker = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private UseDelaySystem _useDelay = default!;
    [Dependency] private ContrabandPermitSystem _contrabandPermit = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedItemSystem _item = default!; // triad deposit box diagnostics
    [Dependency] private IComponentFactory _componentFactory = default!; // triad deposit box diagnostics

    [Dependency] private EntityQuery<StorageComponent> _storageQuery;
    [Dependency] private EntityQuery<ContainerManagerComponent> _containerManagerQuery;
    [Dependency] private EntityQuery<ContrabandPermitItemComponent> _contrabandPermitItemQuery;
    [Dependency] private IChatManager _chat = default!; // triad admin logging for lost items

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<SafetyDepositConsoleComponent, EntInsertedIntoContainerMessage>(OnSlotChanged);
        SubscribeLocalEvent<SafetyDepositConsoleComponent, EntRemovedFromContainerMessage>(OnSlotChanged);
    }

    [SubscribeLocalEvent]
    private void OnConsoleInit(EntityUid uid, SafetyDepositConsoleComponent component, ComponentInit args)
    {
        _itemSlots.AddItemSlot(uid, SafetyDepositConsoleComponent.BoxSlotId, component.BoxSlot);
    }

    [SubscribeLocalEvent]
    private void OnUIOpen(EntityUid uid, SafetyDepositConsoleComponent component, BoundUIOpenedEvent args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        UpdateUI(uid, component, player);
    }

    [SubscribeLocalEvent]
    private async void UpdateUI(EntityUid consoleUid, SafetyDepositConsoleComponent component, EntityUid player)
    {
        if (!TryComp<ActorComponent>(player, out var actor))
            return;

        var userId = actor.PlayerSession.UserId;
        if (!_prefsManager.TryGetCachedPreferences(userId, out var prefs))
            return;

        var characterIndex = prefs.SelectedCharacterIndex;

        // Get all boxes owned by this character from database
        var ownedBoxes = await _dbManager.GetPlayerSafetyDepositBoxes(userId.UserId, characterIndex);

        var boxInfoList = new List<SafetyDepositBoxInfo>();
        foreach (var box in ownedBoxes)
        {
            // A box is considered deposited if:
            // - It has never been withdrawn (!LastWithdrawn.HasValue), OR
            // - It was withdrawn in the current round and still has items
            // A box is considered lost if it was withdrawn in a previous round and has no items
            bool isDeposited;
            if (!box.LastWithdrawn.HasValue)
                isDeposited = true;
            else if (box.LastWithdrawnRoundId.HasValue && box.LastWithdrawnRoundId.Value != _gameTicker.RoundId)
            {
                // Withdrawn in a previous round - lost regardless of items
                isDeposited = false;
            }
            else
            {
                // Withdrawn in current round - deposited only if it has items
                isDeposited = box.Items.Count > 0;
            }

            boxInfoList.Add(new(
                box.BoxId,
                box.OwnerName,
                isDeposited,
                box.Nickname,
                box.ProtoId,
                box.LastWithdrawn,
                box.LastWithdrawnRoundId
            ));
        }

        var boxInSlot = component.BoxSlot.Item;
        SafetyDepositBoxInfo? boxInSlotInfo = null;

        if (boxInSlot != null && TryComp<SafetyDepositBoxComponent>(boxInSlot, out var boxComp) && boxComp.BoxId.HasValue)
        {
            // Get label if it exists
            string? nickname = null;
            if (TryComp<LabelComponent>(boxInSlot.Value, out var labelComp))
            {
                nickname = labelComp.CurrentLabel;
            }

            if (!TryPrototype(boxInSlot.Value, out var boxProto))
                return;

            boxInSlotInfo = new SafetyDepositBoxInfo(
                boxComp.BoxId.Value,
                boxComp.OwnerName ?? "Unknown",
                false,
                nickname,
                boxProto.ToString(),
                null,
                null
            );
        }

        // Triad : Get all available box types from prototypes
        var availableBoxTypes = GetAvailableBoxTypes();

        // Triad (Include bank balance in BUI state for right-side affordability display)
        var bankBalance = 0;
        if (TryComp<BankAccountComponent>(player, out var playerBank))
            bankBalance = playerBank.Balance;

        var state = new SafetyDepositConsoleState(
            boxInfoList,
            0, // No cash display needed anymore
            boxInSlot != null,
            boxInSlotInfo,
            availableBoxTypes,
            _gameTicker.RoundId,
            bankBalance
        );

        _uiSystem.SetUiState(consoleUid, SafetyDepositConsoleUiKey.Key, state);
    }

    // Triad Start : Get all available box types instead of hardcoded
    private List<BoxTypeInfo> GetAvailableBoxTypes()
    {
        var boxTypes = new List<BoxTypeInfo>();

        foreach (var proto in _prototypeManager.EnumeratePrototypes<EntityPrototype>())
        {
            if (proto.TryGetComponent<SafetyDepositBoxComponent>(out var boxComponent))
            {
                boxTypes.Add(new BoxTypeInfo(
                    proto.ID,
                    proto.Name,
                    proto.Description ?? "",
                    boxComponent.Cost
                ));
            }
        }

        // Sort by cost ascending
        boxTypes.Sort((a, b) => a.Cost.CompareTo(b.Cost));

        return boxTypes;
    }
    // Triad End

    [SubscribeLocalEvent]
    private void OnPurchase(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositPurchaseMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (!TryComp<ActorComponent>(player, out var actor))
            return;
        if (!_prototypeManager.TryIndex(args.BoxProtoId, out var proto))
        {
            ConsolePopup(player, "Error: Invalid box size.");
            PlayDenySound(uid, component);
            return;
        }

        if (!proto.TryGetComponent<SafetyDepositBoxComponent>(out var boxComponent))
        {
            ConsolePopup(player, "Error: Invalid box size.");
            PlayDenySound(uid, component);
            return;
        }

        var cost = boxComponent.Cost;
        if (cost <= 0)
        {
            ConsolePopup(player, "Error: Invalid box size.");
            PlayDenySound(uid, component);
            return;
        }

        // Check bank account
        if (!TryComp<BankAccountComponent>(player, out var bank))
        {
            ConsolePopup(player, "Error: No bank account found.");
            PlayDenySound(uid, component);
            return;
        }

        if (bank.Balance < cost)
        {
            ConsolePopup(player, $"Insufficient funds. You need ${cost:N0}, but only have ${bank.Balance:N0}.");
            PlayDenySound(uid, component);
            return;
        }

        // Withdraw from bank
        if (!_bankSystem.TryBankWithdraw(player, cost))
        {
            ConsolePopup(player, "Transaction failed.");
            PlayDenySound(uid, component);
            return;
        }

        // Create the box in the database
        var userId = actor.PlayerSession.UserId;
        if (!_prefsManager.TryGetCachedPreferences(userId, out var prefs))
        {
            ConsolePopup(player, "Error: Could not load character data.");
            PlayDenySound(uid, component);
            return;
        }

        var characterIndex = prefs.SelectedCharacterIndex;
        var characterName = MetaData(player).EntityName;

        PurchaseBoxAsync(uid, component, player, userId.UserId, characterIndex, characterName, proto, cost);
    }

    private async void PurchaseBoxAsync(
        EntityUid consoleUid,
        SafetyDepositConsoleComponent component,
        EntityUid player,
        Guid userId,
        int characterIndex,
        string characterName,
        EntityPrototype prototypeId,
        int cost)
    {
        // Create box in database
        var box = await _dbManager.PurchaseSafetyDepositBox(userId, characterIndex, characterName, prototypeId.ID);

        // Spawn the physical box
        var boxEntity = Spawn(prototypeId.ID, Transform(player).Coordinates);
        var boxComp = EnsureComp<SafetyDepositBoxComponent>(boxEntity);

        boxComp.BoxId = box.BoxId;
        boxComp.OwnerId = userId;
        boxComp.CharacterIndex = characterIndex;
        boxComp.OwnerName = characterName;
        Dirty(boxEntity, boxComp);

        // Try to put it in player's hands
        if (!_hands.TryPickupAnyHand(player, boxEntity))
        {
            _transform.SetLocalRotation(boxEntity, Angle.Zero);
        }

        // Mark the box as withdrawn so it shows "In World" in the UI
        await _dbManager.ClearSafetyDepositBoxItems(box.BoxId, _gameTicker.RoundId);

        ConsolePopup(player, $"Safety deposit box purchased! Box ID: {box.BoxId.ToString()[..8]}...");
        PlayConfirmSound(consoleUid, component);

        _adminLogger.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(player):actor} purchased safety deposit box {box.BoxId} for {cost} credits");

        UpdateUI(consoleUid, component, player);
    }

    [SubscribeLocalEvent]
    private void OnDeposit(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositDepositMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (!TryComp<ActorComponent>(player, out var actor))
            return;

        // Check if there's a box in the slot
        var boxEntity = component.BoxSlot.Item;
        if (boxEntity == null)
        {
            ConsolePopup(player, "Please insert a safety deposit box.");
            PlayDenySound(uid, component);
            return;
        }

        if (!TryComp<SafetyDepositBoxComponent>(boxEntity.Value, out var boxComp) || !boxComp.BoxId.HasValue)
        {
            ConsolePopup(player, "Invalid safety deposit box.");
            PlayDenySound(uid, component);
            return;
        }

        // Verify ownership
        var userId = actor.PlayerSession.UserId;
        if (!_prefsManager.TryGetCachedPreferences(userId, out var prefs))
        {
            ConsolePopup(player, "Error: Could not load character data.");
            PlayDenySound(uid, component);
            return;
        }

        var characterIndex = prefs.SelectedCharacterIndex;
        if (boxComp.OwnerId != userId.UserId || boxComp.CharacterIndex != characterIndex)
        {
            ConsolePopup(player, "This box does not belong to you.");
            PlayDenySound(uid, component);
            return;
        }

        // Serialize the contents
        if (!_storageQuery.TryComp(boxEntity.Value, out var storageComp))
        {
            ConsolePopup(player, "Error: Box has no storage.");
            PlayDenySound(uid, component);
            return;
        }

        // Check for contraband items that cannot be stored
        var invalidItems = new List<string>();
        ContrabandStorageCheck(player, storageComp, ref invalidItems);

        if (invalidItems.Count > 0)
        {
            var itemNames = string.Join(", ", invalidItems);
            ConsolePopup(player, $"Cannot deposit box: The following items cannot be stored in a safety deposit box: {itemNames}");
            PlayDenySound(uid, component);
            return;
        }

        DepositBoxAsync(uid, component, player, boxEntity.Value, boxComp, storageComp);
    }

    private async void DepositBoxAsync(
        EntityUid consoleUid,
        SafetyDepositConsoleComponent component,
        EntityUid player,
        EntityUid boxEntity,
        SafetyDepositBoxComponent boxComp,
        StorageComponent storageComp)
    {
        var entityDataList = new List<string>();
        var saveFailed = false;
        var failedSaves = 0; // triad deposit box diagnostics
        var itemIndex = 0; // triad deposit box diagnostics
        var totalItems = storageComp.StoredItems.Count; // triad deposit box diagnostics
        var problemItems = new List<EntityUid>(); // triad: items that cannot be saved, ejected if the deposit aborts

        Log.Info($"DepositBoxAsync: Box has {storageComp.Container.ContainedEntities.Count} items");

        // triad start: the loop below only walks StoredItems (items with a grid slot). Anything sitting in the
        // container without a grid slot would never be serialized, and the box is deleted afterwards.
        foreach (var contained in storageComp.Container.ContainedEntities)
        {
            if (storageComp.StoredItems.ContainsKey(contained))
                continue;

            saveFailed = true;
            failedSaves++;
            problemItems.Add(contained);
            AlertItemLoss(player, boxComp.BoxId, contained,
                "deposit: item is inside the box container but has no grid slot (StoredItems) so it cannot be saved; deposit aborted and item ejected",
                DescribeStorage(boxEntity, storageComp));
        }
        // triad end

        // Serialize each item in the box - store prototype + component data
        foreach (var (item, location) in storageComp.StoredItems)
        {
            itemIndex++;
            try
            {
                Log.Info($"Serializing item {itemIndex}/{totalItems}: {ToPrettyString(item)}");
                var locationComp = EnsureComp<ItemStorageLocationComponent>(item);
                locationComp.ItemLocation = location;
                using var writer = new StringWriter();
                if (!_loader.TrySaveEntity(item, writer))
                {
                    saveFailed = true;
                    failedSaves++;
                    problemItems.Add(item);
                    AlertItemLoss(player, boxComp.BoxId, item, "deposit: TrySaveEntity returned false",
                        $"item {itemIndex}/{totalItems} at slot {FormatLocation(location)}; {DescribeStorage(boxEntity, storageComp)}");
                    continue;
                }
                entityDataList.Add(writer.ToString());
            }
            catch (Exception ex)
            {
                saveFailed = true;
                failedSaves++;
                problemItems.Add(item);
                AlertItemLoss(player, boxComp.BoxId, item,
                    $"deposit: serialization threw {ex.GetType().Name}: {Truncate(ex.Message, 200)}",
                    $"item {itemIndex}/{totalItems} at slot {FormatLocation(location)}; {DescribeStorage(boxEntity, storageComp)}");
                Log.Error($"Failed to serialize item {ToPrettyString(item)} in safety deposit box: {ex}");
            }
        }

        // Abort rather than delete the box with items that were never saved.
        if (saveFailed)
        {
            // triad: read the names before ejecting so the warning can say exactly which items were the problem
            var problemNames = problemItems.Select(p => Identity.Name(p, EntityManager)).ToList();
            EjectUnsavedItems(consoleUid, storageComp, problemItems);

            _adminLogger.Add(LogType.Action, LogImpact.Medium,
                $"{ToPrettyString(player):actor} safety deposit box {boxComp.BoxId} deposit aborted: {failedSaves} item(s) could not be saved and were ejected from the box: {string.Join(", ", problemNames)}");
            ConsoleWarningPopup(player,
                $"WARNING: DEPOSIT ABORTED! These items could not be saved and were dumped out of the box: {string.Join(", ", problemNames)}. Nothing was deposited. Tell an admin.");
            PlayDenySound(consoleUid, component);
            return;
        }

        Log.Info($"Saving {entityDataList.Count} items to database for box {boxComp.BoxId}");

        // Get nickname from label if it exists
        string? nickname = null;
        if (TryComp<LabelComponent>(boxEntity, out var boxLabel) && !string.IsNullOrEmpty(boxLabel.CurrentLabel))
        {
            nickname = boxLabel.CurrentLabel;
            Log.Info($"Saving box nickname: {nickname}");
        }

        // Save to database
        await _dbManager.DepositSafetyDepositBoxItems(boxComp.BoxId!.Value, entityDataList);

        // Update nickname if one was set
        if (nickname != null)
        {
            await _dbManager.UpdateSafetyDepositBoxNickname(boxComp.BoxId!.Value, nickname);
        }

        // Remove from slot before deleting to properly update UI
        _itemSlots.TryEject(consoleUid, component.BoxSlot, null, out _);

        // Delete the physical box
        QueueDel(boxEntity);

        ConsolePopup(player, "Safety deposit box contents saved. The box has been stored.");
        PlayConfirmSound(consoleUid, component);

        _adminLogger.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(player):actor} deposited safety deposit box {boxComp.BoxId} with {entityDataList.Count} items saved ({storageComp.Container.ContainedEntities.Count} in the box container)");

        UpdateUI(consoleUid, component, player);
    }

    private void ContrabandStorageCheck(
        EntityUid player,
        StorageComponent storageItemComp,
        ref List<string> invalidItems
    )
    {
        foreach (var (item, location) in storageItemComp.StoredItems)
        {
            CheckItemContrabandRecursive(player, item, ref invalidItems);
        }
    }

    private void CheckItemContrabandRecursive(EntityUid player, EntityUid item, ref List<string> invalidItems)
    {
        var itemName = Identity.Name(item, EntityManager);

        _contrabandPermitItemQuery.TryComp(item, out var permitComp);

        if (HasComp<SavingContrabandComponent>(item) && permitComp == null)
            invalidItems.Add(itemName);
        else if (permitComp != null && _contrabandPermit.IsInvalidPermit((item, permitComp), player))
            invalidItems.Add(itemName);

        if (_containerManagerQuery.TryComp(item, out var containerManager))
        {
            foreach (var container in containerManager.Containers.Values)
            {
                foreach (var containedItem in container.ContainedEntities)
                {
                    CheckItemContrabandRecursive(player, containedItem, ref invalidItems);
                }
            }
        }
    }

    private void RecursiveItemInitialization(EntityUid player, EntityUid item)
    {
        if (TryComp<UseDelayComponent>(item, out var useDelayComp))
            _useDelay.ResetAllDelays((item, useDelayComp));

        if (_contrabandPermitItemQuery.TryComp(item, out var permitItem))
            _contrabandPermit.InitializePermitItem((item, permitItem), player); // Set the permit item owner to the box owner's mind

        if (!_containerManagerQuery.TryComp(item, out var containerManager)) // Check nested storage
            return;

        foreach (var container in containerManager.Containers.Values)
        {
            foreach (var storedItem in container.ContainedEntities)
            {
                RecursiveItemInitialization(player, storedItem);
            }
        }
    }
    // Triad end

    [SubscribeLocalEvent]
    private void OnWithdraw(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositWithdrawMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (!TryComp<ActorComponent>(player, out var actor))
            return;

        var userId = actor.PlayerSession.UserId;
        if (!_prefsManager.TryGetCachedPreferences(userId, out var prefs))
            return;

        var characterIndex = prefs.SelectedCharacterIndex;

        WithdrawBoxAsync(uid, component, player, userId.UserId, characterIndex, args.BoxId);
    }

    [SubscribeLocalEvent]
    private void OnReclaim(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositReclaimMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (!TryComp<ActorComponent>(player, out var actor))
            return;

        var userId = actor.PlayerSession.UserId;
        if (!_prefsManager.TryGetCachedPreferences(userId, out var prefs))
            return;

        var characterIndex = prefs.SelectedCharacterIndex;

        ReclaimBoxAsync(uid, component, player, userId.UserId, characterIndex, args.BoxId);
    }

    private async void ReclaimBoxAsync(
        EntityUid consoleUid,
        SafetyDepositConsoleComponent component,
        EntityUid player,
        Guid userId,
        int characterIndex,
        Guid boxId)
    {
        // Get box from database
        var box = await _dbManager.GetSafetyDepositBox(boxId);

        if (box == null)
        {
            ConsolePopup(player, "Box not found.");
            PlayDenySound(consoleUid, component);
            return;
        }

        // Verify ownership
        if (box.OwnerUserId != userId || box.CharacterIndex != characterIndex)
        {
            ConsolePopup(player, "This box does not belong to you.");
            PlayDenySound(consoleUid, component);
            return;
        }

        // Verify box is actually lost (withdrawn in previous round with no items)
        bool isLost = box.LastWithdrawn.HasValue &&
                      box.LastWithdrawnRoundId.HasValue &&
                      box.LastWithdrawnRoundId.Value != _gameTicker.RoundId &&
                      box.Items.Count == 0;

        if (!isLost)
        {
            ConsolePopup(player, "This box is not lost and cannot be reclaimed.");
            PlayDenySound(consoleUid, component);
            return;
        }

        // Delete the database record
        await _dbManager.DeleteSafetyDepositBox(boxId);

        // Create a new database record for the replacement box
        var newBox = await _dbManager.PurchaseSafetyDepositBox(
            userId,
            characterIndex,
            MetaData(player).EntityName,
            box.ProtoId
        );

        // Spawn a new empty physical box
        string prototypeId = box.ProtoId;

        var boxEntity = Spawn(prototypeId, Transform(player).Coordinates);
        var boxComp = EnsureComp<SafetyDepositBoxComponent>(boxEntity);
        boxComp.BoxId = newBox.BoxId;
        boxComp.OwnerId = userId;
        boxComp.CharacterIndex = characterIndex;
        boxComp.OwnerName = MetaData(player).EntityName;
        Dirty(boxEntity, boxComp);

        // Mark the box as withdrawn in the current round (since we're giving them a physical box)
        await _dbManager.ClearSafetyDepositBoxItems(newBox.BoxId, _gameTicker.RoundId);

        // Restore nickname if one was saved
        if (!string.IsNullOrEmpty(box.Nickname))
        {
            _label.Label(boxEntity, box.Nickname);
        }

        // Try to put it in player's hands
        if (!_hands.TryPickupAnyHand(player, boxEntity))
        {
            _transform.SetLocalRotation(boxEntity, Angle.Zero);
        }

        ConsolePopup(player, "Lost box reclaimed! A new empty box has been issued.");
        PlayConfirmSound(consoleUid, component);

        _adminLogger.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(player):actor} reclaimed lost safety deposit box {boxId}");

        UpdateUI(consoleUid, component, player);
    }

    // Triad : add OnRemove function, to remove not needed boxes
    [SubscribeLocalEvent]
    private void OnRemove(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositRemoveMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (!TryComp<ActorComponent>(player, out var actor))
            return;

        var userId = actor.PlayerSession.UserId;
        if (!_prefsManager.TryGetCachedPreferences(userId, out var prefs))
            return;

        var characterIndex = prefs.SelectedCharacterIndex;

        RemoveBoxAsync(uid, component, player, userId.UserId, characterIndex, args.BoxId);
    }

    private async void RemoveBoxAsync(
        EntityUid consoleUid,
        SafetyDepositConsoleComponent component,
        EntityUid player,
        Guid userId,
        int characterIndex,
        Guid boxId)
    {
        // Get box from database
        var box = await _dbManager.GetSafetyDepositBox(boxId);

        if (box == null)
        {
            ConsolePopup(player, "Box not found.");
            PlayDenySound(consoleUid, component);
            return;
        }

        // Verify ownership
        if (box.OwnerUserId != userId || box.CharacterIndex != characterIndex)
        {
            ConsolePopup(player, "This box does not belong to you.");
            PlayDenySound(consoleUid, component);
            return;
        }

        // Check if box is deposited (in database) OR lost (withdrawn in previous round with no items)
        // Box CAN be removed if:
        // - It's deposited (IsDeposited = true) - items are safely in database
        // - It's lost (withdrawn in previous round, no items) - box is missing
        // Box CANNOT be removed if:
        // - It's "in world" (withdrawn in current round, not deposited back)

        bool isDeposited;
        if (!box.LastWithdrawn.HasValue)
            isDeposited = true;
        else if (box.LastWithdrawnRoundId.HasValue && box.LastWithdrawnRoundId.Value != _gameTicker.RoundId)
        {
            // Withdrawn in a previous round - lost regardless of items
            isDeposited = false;
        }
        else
        {
            // Withdrawn in current round - deposited only if it has items
            isDeposited = box.Items.Count > 0;
        }

        bool isLost = box.LastWithdrawn.HasValue &&
                      box.LastWithdrawnRoundId.HasValue &&
                      box.LastWithdrawnRoundId.Value != _gameTicker.RoundId &&
                      box.Items.Count == 0;

        if (!isDeposited && !isLost)
        {
            ConsolePopup(player, "This box is currently in the world and cannot be removed. Deposit it first or wait until it's lost.");
            PlayDenySound(consoleUid, component);
            return;
        }

        // Delete the database record
        await _dbManager.DeleteSafetyDepositBox(boxId);

        ConsolePopup(player, "Safety deposit box permanently removed.");
        PlayConfirmSound(consoleUid, component);

        _adminLogger.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(player):actor} removed safety deposit box {boxId}");

        UpdateUI(consoleUid, component, player);
    }

    private async void WithdrawBoxAsync(
        EntityUid consoleUid,
        SafetyDepositConsoleComponent component,
        EntityUid player,
        Guid userId,
        int characterIndex,
        Guid boxId)
    {
        // Get box from database
        var box = await _dbManager.GetSafetyDepositBox(boxId);

        if (box == null)
        {
            ConsolePopup(player, "Box not found.");
            PlayDenySound(consoleUid, component);
            return;
        }

        Log.Info($"WithdrawBoxAsync: Retrieved box {boxId} with {box.Items.Count} items from database");

        // Verify ownership
        if (box.OwnerUserId != userId || box.CharacterIndex != characterIndex)
        {
            ConsolePopup(player, "This box does not belong to you.");
            PlayDenySound(consoleUid, component);
            return;
        }

        // Spawn the physical box (use stored box size to determine prototype);

        var boxEntity = Spawn(box.ProtoId, Transform(player).Coordinates);
        var boxComp = EnsureComp<SafetyDepositBoxComponent>(boxEntity);
        boxComp.BoxId = box.BoxId;
        boxComp.OwnerId = userId;
        boxComp.CharacterIndex = characterIndex;
        // Use current character name instead of stored name in case they changed it
        boxComp.OwnerName = MetaData(player).EntityName;
        Dirty(boxEntity, boxComp);

        // Restore nickname if one was saved
        if (!string.IsNullOrEmpty(box.Nickname))
        {
            _label.Label(boxEntity, box.Nickname);
            Log.Info($"Restored box nickname: {box.Nickname}");
        }

        // Deserialize and spawn items into the box
        // triad: counters feed the summary admin log at the end of the withdraw
        var restoredCount = 0;
        var relocatedCount = 0;
        var droppedCount = 0;
        var failedToLoadCount = 0;
        var dbItemIndex = 0;
        var failedLoadLabels = new List<string>(); // triad: shown to the player in the warning popup
        var droppedItemNames = new List<string>(); // triad: shown to the player in the warning popup

        if (_storageQuery.TryComp(boxEntity, out var storageComp))
        {
            foreach (var itemData in box.Items)
            {
                dbItemIndex++;
                EntityUid? loadedItem = null; // triad: lets the catch block report the item if the failure came after loading
                try
                {
                    using var reader = new StringReader(itemData.EntityData);
                    if (!_loader.TryLoadEntity(reader, "safety deposit box", out var entity))
                    {
                        failedToLoadCount++;
                        failedLoadLabels.Add(StoredItemLabel(itemData, dbItemIndex));
                        // triad: this raw data is about to be cleared from the database, so keep a copy in the server log.
                        Log.Error($"Safety deposit box {boxId}: item {dbItemIndex}/{box.Items.Count} could not be loaded. Raw item data:\n{itemData.EntityData}");
                        AlertItemLoss(player, boxId, null, "withdraw: TryLoadEntity failed (item data could not be loaded)",
                            $"{DescribeStoredItemData(itemData, dbItemIndex, box.Items.Count)}; {DescribeStorage(boxEntity, storageComp)}");

                        continue;
                    }

                    var itemEntity = entity.Value.Owner;
                    loadedItem = itemEntity;
                    // Mark item as having been stored in a deposit box
                    EnsureComp<SafetyDepositStoredComponent>(itemEntity);
                    TryComp<ItemComponent>(itemEntity, out var entityComp);
                    Entity<ItemComponent?> insertEnt = (itemEntity, entityComp);
                    Entity<StorageComponent?> storage = (boxEntity, storageComp);

                    RecursiveItemInitialization(player, itemEntity); // Triad

                    // triad: remember the slot the item was saved in so failures can report it
                    ItemStorageLocation? savedLocation = null;
                    if (TryComp<ItemStorageLocationComponent>(itemEntity, out var locationComp))
                    {
                        savedLocation = locationComp.ItemLocation;

                        if (_storage.InsertAt(storage, insertEnt, locationComp.ItemLocation, out _, playSound: false))
                        {
                            restoredCount++;
                            continue;
                        }
                    }

                    // triad: the saved slot did not work (or there was none). Work out why now, before the fallback
                    // insert below changes the state, so the log can say whether it was out of bounds, occupied, etc.
                    var placementDiagnosis = DescribePlacementFailure(boxEntity, storageComp, itemEntity, savedLocation);

                    // Insert into storage
                    // If it can't be inserted into storage, drop it
                    if (!_storage.Insert(boxEntity, itemEntity, out _, storageComp: storageComp, playSound: false))
                    {
                        droppedCount++;
                        droppedItemNames.Add(Identity.Name(itemEntity, EntityManager));
                        var targetCoords = boxEntity.ToCoordinates();
                        _transform.SetCoordinates(itemEntity, targetCoords);
                        AlertItemLoss(player, boxId, itemEntity, "withdraw: no storage space, item dropped on the floor",
                            $"db item {dbItemIndex}/{box.Items.Count}; {placementDiagnosis}");
                    }
                    // Storage's OnEntInserted force-removes the item when no grid space is free while Insert still
                    // returns true, so verify the item is really still inside the box.
                    else if (!_container.TryGetContainingContainer((itemEntity, null, null), out var held)
                             || held.Owner != boxEntity)
                    {
                        droppedCount++;
                        droppedItemNames.Add(Identity.Name(itemEntity, EntityManager));
                        AlertItemLoss(player, boxId, itemEntity, "withdraw: item was ejected from the box (no free slot)",
                            $"db item {dbItemIndex}/{box.Items.Count}; {placementDiagnosis}");
                    }
                    else
                    {
                        restoredCount++;

                        // triad: not a loss, but the item did not come back where it was deposited. Record it so
                        // slot problems (like items landing in the wrong spot) can be spotted.
                        if (savedLocation is { } saved
                            && storageComp.StoredItems.TryGetValue(itemEntity, out var actual)
                            && (actual.Position != saved.Position || actual.Direction != saved.Direction))
                        {
                            relocatedCount++;
                            var relocationText =
                                $"saved slot {FormatLocation(saved)} could not be used, item placed at {FormatLocation(actual)} instead";
                            Log.Warning($"Safety deposit box {boxId}: {relocationText}. {DescribeItem(itemEntity, verbose: false)}; {placementDiagnosis}");
                            _adminLogger.Add(LogType.Action, LogImpact.Low,
                                $"{ToPrettyString(player):actor} safety deposit box {boxId} item restored to a different slot: {relocationText}. {Truncate(DescribeItem(itemEntity, verbose: false), MaxDetailChars)} | {Truncate(placementDiagnosis, MaxDetailChars)}");
                        }
                    }

                }
                catch (Exception ex)
                {
                    failedToLoadCount++;
                    failedLoadLabels.Add(loadedItem is { } failedItem && Exists(failedItem)
                        ? Identity.Name(failedItem, EntityManager)
                        : StoredItemLabel(itemData, dbItemIndex));
                    AlertItemLoss(player, boxId, loadedItem,
                        $"withdraw: exception {ex.GetType().Name}: {Truncate(ex.Message, 200)}",
                        DescribeStoredItemData(itemData, dbItemIndex, box.Items.Count));
                    Log.Error($"Failed to deserialize item from safety deposit box {boxId}: {ex}");
                    Log.Error($"Safety deposit box {boxId}: item {dbItemIndex}/{box.Items.Count} raw item data:\n{itemData.EntityData}");
                }
            }
        }
        else
        {
            Log.Error($"Box entity {boxEntity} has no StorageComponent!");

            // triad: with no storage nothing can be restored, yet the database rows are cleared below. Report every
            // item and keep its raw data in the server log.
            foreach (var itemData in box.Items)
            {
                dbItemIndex++;
                failedToLoadCount++;
                failedLoadLabels.Add(StoredItemLabel(itemData, dbItemIndex));
                Log.Error($"Safety deposit box {boxId}: item {dbItemIndex}/{box.Items.Count} was never restored (box has no storage). Raw item data:\n{itemData.EntityData}");
                AlertItemLoss(player, boxId, null, "withdraw: box entity has no StorageComponent, item was never restored",
                    $"{DescribeStoredItemData(itemData, dbItemIndex, box.Items.Count)}; box entity {ToPrettyString(boxEntity)} proto {box.ProtoId}");
            }
        }

        // Clear items from database
        await _dbManager.ClearSafetyDepositBoxItems(boxId, _gameTicker.RoundId);

        // Try to put it in player's hands or place it near them
        if (!_hands.TryPickupAnyHand(player, boxEntity))
        {
            _transform.SetLocalRotation(boxEntity, Angle.Zero);
        }

        // triad: if anything was lost or dropped, replace the normal success message with a large red warning
        var hadProblems = failedLoadLabels.Count > 0 || droppedItemNames.Count > 0;
        if (hadProblems)
        {
            var warning = "WARNING: BOX RETRIEVED WITH PROBLEMS!";
            if (failedLoadLabels.Count > 0)
                warning += $" These items could not be loaded from storage: {JoinLimited(failedLoadLabels)}.";
            if (droppedItemNames.Count > 0)
                warning += $" These items did not fit and were dropped on the floor: {JoinLimited(droppedItemNames)}.";
            warning += " Tell an admin.";

            ConsoleWarningPopup(player, warning);
            PlayDenySound(consoleUid, component);
        }
        else
        {
            ConsolePopup(player, "Safety deposit box retrieved.");
            PlayConfirmSound(consoleUid, component);
        }

        // triad: one summary line with the box context and every problem item, so a single log entry tells the story
        var problemText = string.Empty;
        if (hadProblems)
        {
            var failedText = failedLoadLabels.Count > 0 ? string.Join(", ", failedLoadLabels) : "none";
            var droppedText = droppedItemNames.Count > 0 ? string.Join(", ", droppedItemNames) : "none";
            problemText = $". Failed to load: {failedText}. Dropped or ejected: {droppedText}";
            Log.Warning($"Safety deposit box {boxId} withdrawn by {ToPrettyString(player)} with problems{problemText}");
        }

        _adminLogger.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(player):actor} withdrew safety deposit box {boxId} (proto {box.ProtoId}, owner {box.OwnerName}, round {_gameTicker.RoundId}) with {box.Items.Count} items in the database: {restoredCount} restored ({relocatedCount} in a different slot than saved), {droppedCount} dropped or ejected, {failedToLoadCount} failed{problemText}");

        UpdateUI(consoleUid, component, player);
    }
    // triad start
    /// <summary>
    /// Raises an Extreme-impact admin log (shown as an admin alert) when a safety deposit box item is lost,
    /// dropped or fails to save/load. THIS ERROR SHOULD NOT BE RAISED FOR NORMAL BEHAVIOR, ONLY FOR UNEXPECTED FAILURES. It is expected that some items may be dropped if the box is full or the item cannot be inserted into storage.
    /// </summary>
    private void AlertItemLoss(EntityUid player, Guid? boxId, EntityUid? item, string reason, string? details = null)
    {
        // Full description for the admin log and server log. The chat alert only gets a short label so it stays readable.
        var itemText = DescribeItem(item);
        var detailText = string.IsNullOrEmpty(details) ? string.Empty : $" | {Truncate(details, MaxDetailChars)}";

        var shortItemText = item is { } i && Exists(i)
            ? DescribeItem(item, verbose: false)
            : details != null ? Truncate(details, MaxAlertDetailChars) : "unknown item";

        // Server log gets the untruncated details.
        var fullDetailText = string.IsNullOrEmpty(details) ? string.Empty : $" | {details}";
        Log.Warning($"Safety deposit box item fault: player {ToPrettyString(player)}, box {boxId}, {itemText} - {reason}{fullDetailText}");

        _adminLogger.Add(LogType.Action, LogImpact.Medium,
            $"SAFETY DEPOSIT BOX ITEM LOSS. System error: {ToPrettyString(player):actor}, box {boxId}, {Truncate(itemText, MaxDetailChars)} - {reason}{detailText}");
        _chat.SendAdminAlert(player, $"Safety deposit box item fault detected. Check admin logs: box {boxId}, {shortItemText} - {reason}");
    }

    // Matches `- proto: Foo` entries in a serialized entity file. Used to read prototype ids out of stored item data.
    private static readonly Regex StoredProtoRegex = new(
        @"^\s*-\s*proto:\s*""?(?<id>[^""\r\n]*?)""?\s*$",
        RegexOptions.Multiline | RegexOptions.Compiled);

    // Matches `- type: Foo` entries (component declarations) in a serialized entity file.
    private static readonly Regex StoredComponentTypeRegex = new(
        @"^\s*-\s*type:\s*(?<name>[A-Za-z0-9_]+)\s*$",
        RegexOptions.Multiline | RegexOptions.Compiled);

    // Cap on how much detail goes into one admin log entry, and into the chat admin alert.
    private const int MaxDetailChars = 1500;
    private const int MaxAlertDetailChars = 250;

    private static string Truncate(string text, int maxChars)
    {
        return text.Length <= maxChars ? text : text[..maxChars] + "...";
    }

    /// <summary>
    /// Joins names for a player-facing warning, cutting long lists short so the popup stays readable.
    /// </summary>
    private static string JoinLimited(IReadOnlyList<string> names, int max = 6)
    {
        if (names.Count <= max)
            return string.Join(", ", names);

        return $"{string.Join(", ", names.Take(max))} and {names.Count - max} more";
    }

    /// <summary>
    /// Reads the distinct prototype ids out of serialized entity data (the item plus anything nested inside it).
    /// </summary>
    private static List<string> GetStoredProtoIds(string yaml)
    {
        var protoIds = new List<string>();
        foreach (Match match in StoredProtoRegex.Matches(yaml))
        {
            var id = match.Groups["id"].Value.Trim();
            if (id.Length > 0 && !protoIds.Contains(id))
                protoIds.Add(id);
        }

        return protoIds;
    }

    /// <summary>
    /// Short label for a stored row that could not be loaded, for the player-facing warning. Prefers prototypes that
    /// no longer exist, since those are the likely culprit.
    /// </summary>
    private string StoredItemLabel(WayfarerSafetyDepositBoxItem row, int index)
    {
        try
        {
            var protoIds = GetStoredProtoIds(row.EntityData ?? string.Empty);
            if (protoIds.Count == 0)
                return $"unreadable item #{index}";

            var missing = protoIds.Where(p => !_prototypeManager.HasIndex<EntityPrototype>(p)).ToList();
            if (missing.Count > 0)
                return $"{string.Join("/", missing.Take(3))} (prototype no longer exists)";

            return string.Join("/", protoIds.Take(3));
        }
        catch (Exception)
        {
            return $"item #{index}";
        }
    }

    private static string FormatLocation(ItemStorageLocation location)
    {
        return $"({location.Position.X},{location.Position.Y}) facing {location.Direction}";
    }

    private static string FormatShape(IReadOnlyList<Box2i> shape)
    {
        var parts = new List<string>(shape.Count);
        foreach (var box in shape)
        {
            parts.Add($"({box.Left},{box.Bottom})-({box.Right},{box.Top})");
        }

        return string.Join(" ", parts);
    }

    /// <summary>
    /// Describes a live item entity for the deposit box logs. Never throws: logging must not break a deposit or withdraw.
    /// With <paramref name="verbose"/> false only the entity, prototype and name are included.
    /// </summary>
    private string DescribeItem(EntityUid? item, bool verbose = true)
    {
        if (item is not { } uid || !Exists(uid))
            return "unknown item";

        try
        {
            var meta = MetaData(uid);
            var sb = new StringBuilder();
            sb.Append($"{ToPrettyString(uid)} [proto {meta.EntityPrototype?.ID ?? "none"}, name \"{meta.EntityName}\"");

            if (!verbose)
            {
                sb.Append(']');
                return sb.ToString();
            }

            if (TryComp<ItemComponent>(uid, out var itemComp))
                sb.Append($", size {itemComp.Size}, shape {FormatShape(_item.GetItemShape((uid, itemComp)))}");
            else
                sb.Append(", no ItemComponent");

            if (TryComp<StackComponent>(uid, out var stack))
                sb.Append($", stack {stack.StackTypeId} x{stack.Count}");

            if (TryComp<ItemStorageLocationComponent>(uid, out var locationComp))
                sb.Append($", saved slot {FormatLocation(locationComp.ItemLocation)}");

            if (HasComp<SafetyDepositStoredComponent>(uid))
                sb.Append(", previously deposited");

            if (Transform(uid).Anchored)
                sb.Append(", anchored");

            if (_container.TryGetContainingContainer((uid, null, null), out var holder))
                sb.Append($", in container {holder.ID} of {ToPrettyString(holder.Owner)}");

            var contents = DescribeContents(uid);
            if (contents != null)
                sb.Append($", contents {contents}");

            sb.Append($", components {DescribeComponents(uid)}]");
            return sb.ToString();
        }
        catch (Exception ex)
        {
            return $"{ToPrettyString(uid)} (could not describe item: {ex.GetType().Name})";
        }
    }

    /// <summary>
    /// Lists what is inside an item's containers (bags, boxes, magazines), or null if it holds nothing.
    /// </summary>
    private string? DescribeContents(EntityUid item)
    {
        if (!_containerManagerQuery.TryComp(item, out var manager))
            return null;

        var total = 0;
        var names = new List<string>();
        foreach (var container in manager.Containers.Values)
        {
            foreach (var contained in container.ContainedEntities)
            {
                total++;
                if (names.Count < 8)
                    names.Add($"{MetaData(contained).EntityPrototype?.ID ?? "none"} in {container.ID}");
            }
        }

        if (total == 0)
            return null;

        return $"{total}: {string.Join(", ", names)}{(total > names.Count ? ", ..." : string.Empty)}";
    }

    private string DescribeComponents(EntityUid uid)
    {
        var names = new List<string>();
        foreach (var comp in EntityManager.GetComponents(uid))
        {
            names.Add(_componentFactory.GetComponentName(comp.GetType()));
        }

        return $"{names.Count}: {string.Join(", ", names)}";
    }

    /// <summary>
    /// Describes a deposit box's storage grid and how full it is.
    /// </summary>
    private string DescribeStorage(EntityUid box, StorageComponent storage)
    {
        try
        {
            var bounds = storage.Grid.GetBoundingBox();
            var maxItemSize = _storage.GetMaxItemSize((box, storage));
            return $"box entity {ToPrettyString(box)} [proto {MetaData(box).EntityPrototype?.ID ?? "none"}, " +
                   $"grid ({bounds.Left},{bounds.Bottom})-({bounds.Right},{bounds.Top}) in {storage.Grid.Count} region(s), " +
                   $"{storage.Container.ContainedEntities.Count} in container, {storage.StoredItems.Count} with a grid slot, " +
                   $"max item size {maxItemSize.ID}]";
        }
        catch (Exception ex)
        {
            return $"box entity {ToPrettyString(box)} (could not describe storage: {ex.GetType().Name})";
        }
    }

    /// <summary>
    /// Explains why an item could not be put back where it was saved: whether the saved slot is inside the grid,
    /// whether the item fits there, whether storage would accept it at all and where the first free slot is.
    /// Call this BEFORE any fallback insert so the answers reflect the state that caused the failure.
    /// </summary>
    private string DescribePlacementFailure(EntityUid box, StorageComponent storage, EntityUid item, ItemStorageLocation? savedLocation)
    {
        try
        {
            var sb = new StringBuilder();
            sb.Append(DescribeStorage(box, storage));

            if (!TryComp<ItemComponent>(item, out var itemComp))
            {
                sb.Append("; item has no ItemComponent so it cannot be placed on a storage grid");
                return sb.ToString();
            }

            Entity<ItemComponent?> itemEnt = (item, itemComp);
            Entity<StorageComponent?> storageEnt = (box, storage);

            if (savedLocation is { } saved)
            {
                var inBounds = storage.Grid.GetBoundingBox().Contains(saved.Position);
                var fits = _storage.ItemFitsInGridLocation(itemEnt, storageEnt, saved);
                sb.Append($"; saved slot {FormatLocation(saved)}: inside grid bounds {inBounds}, free for this item {fits}");
            }
            else
            {
                sb.Append("; item had no saved slot");
            }

            sb.Append(_storage.CanInsert(box, item, out var reason, storage, itemComp)
                ? "; storage would accept the item"
                : $"; storage rejects the item ({reason ?? "no reason given"})");

            sb.Append(_storage.TryGetAvailableGridSpace(storageEnt, itemEnt, out var freeSlot)
                ? $"; first free slot {FormatLocation(freeSlot.Value)}"
                : "; no free slot for this item");

            return sb.ToString();
        }
        catch (Exception ex)
        {
            return $"could not diagnose placement failure: {ex.GetType().Name}";
        }
    }

    /// <summary>
    /// Describes a stored database row when no live entity exists (the data failed to load). Reads the prototype ids,
    /// component types and saved slot straight from the serialized data, and flags prototypes or components that no
    /// longer exist, which is the usual reason old saved data stops loading.
    /// </summary>
    private string DescribeStoredItemData(WayfarerSafetyDepositBoxItem row, int index, int total)
    {
        try
        {
            var yaml = row.EntityData ?? string.Empty;
            var sb = new StringBuilder();
            sb.Append($"db item {index}/{total} (row id {row.Id}, deposited {row.DepositDate:u}, {yaml.Length} chars of data)");

            if (yaml.Length == 0)
            {
                sb.Append("; item data is empty");
                return sb.ToString();
            }

            var protoIds = GetStoredProtoIds(yaml);

            if (protoIds.Count == 0)
            {
                sb.Append("; no prototype ids found in the data (malformed?)");
            }
            else
            {
                var missing = protoIds.Where(p => !_prototypeManager.HasIndex<EntityPrototype>(p)).ToList();
                if (missing.Count > 0)
                    sb.Append($"; MISSING PROTOTYPES (renamed or removed?): {string.Join(", ", missing)}");

                // The data holds the item plus anything nested inside it, so this is every prototype involved.
                sb.Append($"; prototypes in data ({protoIds.Count}): {string.Join(", ", protoIds.Take(12))}{(protoIds.Count > 12 ? ", ..." : string.Empty)}");
            }

            var unknownComponents = new List<string>();
            foreach (Match match in StoredComponentTypeRegex.Matches(yaml))
            {
                var name = match.Groups["name"].Value;
                if (!unknownComponents.Contains(name) && !_componentFactory.TryGetRegistration(name, out _))
                    unknownComponents.Add(name);
            }

            if (unknownComponents.Count > 0)
                sb.Append($"; UNKNOWN COMPONENT TYPES (renamed or removed?): {string.Join(", ", unknownComponents)}");

            var locationIndex = yaml.IndexOf("type: ItemStorageLocation", StringComparison.Ordinal);
            if (locationIndex >= 0)
            {
                var end = yaml.IndexOf("- type:", locationIndex + 10, StringComparison.Ordinal);
                var block = end > locationIndex
                    ? yaml[locationIndex..end]
                    : yaml[locationIndex..Math.Min(yaml.Length, locationIndex + 200)];
                sb.Append($"; saved slot data: {Regex.Replace(block, @"\s+", " ").Trim()}");
            }
            else
            {
                sb.Append("; no ItemStorageLocation in the data (item has no saved slot)");
            }

            return sb.ToString();
        }
        catch (Exception ex)
        {
            return $"db item {index}/{total} (could not describe stored data: {ex.GetType().Name})";
        }
    }
    // triad end
    private void OnSlotChanged(EntityUid uid, SafetyDepositConsoleComponent component, ContainerModifiedMessage args)
    {
        // Update UI for anyone who has this console's UI open
        foreach (var actor in _uiSystem.GetActors(uid, SafetyDepositConsoleUiKey.Key))
        {
            UpdateUI(uid, component, actor);
        }
    }

    private void PlayDenySound(EntityUid uid, SafetyDepositConsoleComponent component)
    {
        _audio.PlayPvs(component.ErrorSound, uid);
    }

    private void PlayConfirmSound(EntityUid uid, SafetyDepositConsoleComponent component)
    {
        _audio.PlayPvs(component.ConfirmSound, uid);
    }

    private void ConsolePopup(EntityUid actor, string text)
    {
        _popup.PopupEntity(text, actor, actor);
    }

    // triad start: large red warning popup, and ejecting items that cannot be saved
    private void ConsoleWarningPopup(EntityUid actor, string text)
    {
        _popup.PopupEntity(text, actor, actor, PopupType.LargeCaution);
    }

    /// <summary>
    /// Dumps items that cannot be saved out of the box and onto the floor at the console, so the player can see them
    /// and try the deposit again without them.
    /// </summary>
    private void EjectUnsavedItems(EntityUid consoleUid, StorageComponent storageComp, List<EntityUid> items)
    {
        var coordinates = Transform(consoleUid).Coordinates;
        foreach (var item in items)
        {
            if (!Exists(item))
                continue;

            if (!_container.Remove(item, storageComp.Container, destination: coordinates, force: true))
                Log.Error($"Could not eject unsaveable item {ToPrettyString(item)} from its safety deposit box");
        }
    }
    // triad end

    public bool HasActiveDepositBoxInWorld(EntityUid actor, out List<EntityUid> box)
    {
        box = new List<EntityUid>();

        if (!TryComp<ActorComponent>(actor, out var actorComp))
            return false;

        var plrGuid = actorComp.PlayerSession.UserId.UserId;

        var query = EntityQueryEnumerator<SafetyDepositBoxComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (comp.OwnerId == plrGuid)
                box.Add(uid);
        }

        return box.Count > 0;
    }
}
