using Content.Shared.Speech;
using Robust.Shared.Prototypes;

namespace Content.Shared._Triad.Harpy;

/// <summary>
/// Swaps allowed emotes on both sides, since the client builds the emote radial from them.
/// </summary>
// Reference: EmotesMenu and SharedChatSystem.AllowedToUseEmote, which both filter emotes by AllowedEmotes.
public abstract class SharedHarpyVoiceMimicrySystem : EntitySystem
{
    [Dependency] private IPrototypeManager _protoManager = default!;
    [Dependency] private IComponentFactory _componentFactory = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HarpyVoiceMimicryComponent, ComponentStartup>(OnStartup);
    }

    private void OnStartup(Entity<HarpyVoiceMimicryComponent> ent, ref ComponentStartup args)
    {
        if (TryComp<SpeechComponent>(ent, out var speech))
            ent.Comp.OriginalAllowedEmotes = new(speech.AllowedEmotes);

        UpdateAllowedEmotes(ent);
    }

    // This one will update all the allowed emotes. Get all the HarpyVoiceMimicry from yml and set which emotes is allowed.
    protected void UpdateAllowedEmotes(Entity<HarpyVoiceMimicryComponent> ent)
    {
        if (ent.Comp.OriginalAllowedEmotes == null || !TryComp<SpeechComponent>(ent, out var speech))
            return;

        var selected = ent.Comp.Selected ?? ent.Comp.Default;
        if (selected == ent.Comp.Default)
        {
            speech.AllowedEmotes = new(ent.Comp.OriginalAllowedEmotes);
            return;
        }

        if (!_protoManager.TryIndex(selected, out var species)
            || !_protoManager.TryIndex(species.Prototype, out var mob)
            || !mob.TryGetComponent<SpeechComponent>(out var speciesSpeech, _componentFactory))
            return;

        speech.AllowedEmotes = new(speciesSpeech.AllowedEmotes);
    }
}
