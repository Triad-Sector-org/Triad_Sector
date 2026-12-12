using System.Linq;
using Content.Shared._Triad.Harpy;
using Content.Shared.Actions;
using Content.Shared.Chat.Prototypes;
using Content.Shared.Humanoid;
using Content.Shared.Popups;
using Content.Shared.Speech;
using Content.Shared.Speech.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Triad.Harpy;

public sealed class HarpyVoiceMimicrySystem : SharedHarpyVoiceMimicrySystem
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IComponentFactory _factory = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HarpyVoiceMimicryComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<HarpyVoiceMimicryComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<HarpyVoiceMimicryComponent, HarpyVoiceMimicrySelectMessage>(OnSelect);
    }

    // Reference: HarpySingerSystem adds and removes its action the same way.
    private void OnMapInit(Entity<HarpyVoiceMimicryComponent> ent, ref MapInitEvent args)
    {
        _actions.AddAction(ent.Owner, ref ent.Comp.ActionEntity, ent.Comp.Action);
        ent.Comp.Selected = ent.Comp.Default;
        Dirty(ent);
    }

    private void OnShutdown(Entity<HarpyVoiceMimicryComponent> ent, ref ComponentShutdown args)
    {
        _actions.RemoveAction(ent.Owner, ent.Comp.ActionEntity);
    }

    private void OnSelect(Entity<HarpyVoiceMimicryComponent> ent, ref HarpyVoiceMimicrySelectMessage args)
    {
        if (args.Actor != ent.Owner || args.Species == ent.Comp.Selected)
            return;

        var isDefault = args.Species == ent.Comp.Default;
        if (!isDefault && !ent.Comp.Species.Contains(args.Species))
            return;

        if (!_proto.TryIndex(args.Species, out var species))
            return;

        if (ent.Comp.Selected == ent.Comp.Default)
            StoreOriginal(ent);

        if (isDefault)
            Restore(ent);
        else if (!Mimic(ent, species.Prototype))
            return;

        ent.Comp.Selected = args.Species;
        Dirty(ent);
        UpdateAllowedEmotes(ent);

        _popup.PopupEntity(Loc.GetString("harpy-voice-mimicry-popup", ("species", Loc.GetString(species.Name))), ent.Owner, ent.Owner);
    }

    // Reference: SpeechSoundsReplacerSystem keeps PreviousSound to restore the speech sound.
    private void StoreOriginal(Entity<HarpyVoiceMimicryComponent> ent)
    {
        ent.Comp.OriginalSpeechSounds = CompOrNull<SpeechComponent>(ent)?.SpeechSounds;

        var sounds = CompOrNull<VocalComponent>(ent)?.Sounds;
        ent.Comp.OriginalEmoteSounds = sounds == null ? null : new(sounds);
    }

    private void Restore(Entity<HarpyVoiceMimicryComponent> ent)
    {
        if (TryComp<SpeechComponent>(ent, out var speech))
            speech.SpeechSounds = ent.Comp.OriginalSpeechSounds;

        if (ent.Comp.OriginalEmoteSounds != null && TryComp<VocalComponent>(ent, out var vocal))
            SetEmoteSounds(ent, vocal, new(ent.Comp.OriginalEmoteSounds));
    }

    // Check if can be mimic or not
    private bool Mimic(EntityUid uid, EntProtoId mobProto)
    {
        if (!_proto.TryIndex(mobProto, out var proto))
            return false;

        if (TryComp<SpeechComponent>(uid, out var speech)
            && proto.TryGetComponent<SpeechComponent>(out var speciesSpeech, _factory))
        {
            speech.SpeechSounds = speciesSpeech.SpeechSounds;
        }

        if (TryComp<VocalComponent>(uid, out var vocal)
            && proto.TryGetComponent<VocalComponent>(out var speciesVocal, _factory)
            && speciesVocal.Sounds is { Count: > 0 })
        {
            var sounds = new Dictionary<Sex, ProtoId<EmoteSoundsPrototype>>(speciesVocal.Sounds);
            var fallback = sounds.GetValueOrDefault(Sex.Unsexed, sounds.Values.First());
            foreach (var sex in Enum.GetValues<Sex>())
            {
                sounds.TryAdd(sex, fallback);
            }

            SetEmoteSounds(uid, vocal, sounds);
        }

        return true;
    }

    // Reference VocalSystem.LoadSounds() grab the emote sounds by sex.
    private void SetEmoteSounds(EntityUid uid, VocalComponent vocal, Dictionary<Sex, ProtoId<EmoteSoundsPrototype>> sounds)
    {
        vocal.Sounds = sounds;

        var sex = CompOrNull<HumanoidAppearanceComponent>(uid)?.Sex ?? Sex.Unsexed;
        if (sounds.TryGetValue(sex, out var id))
            _proto.TryIndex(id, out vocal.EmoteSounds);

        Dirty(uid, vocal);
    }
}
