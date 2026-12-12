using Content.Shared._Triad.Harpy;
using Robust.Client.UserInterface;
using Robust.Shared.Prototypes;

namespace Content.Client._Triad.Harpy;

// Reference: ToggleableClothingBoundUserInterface.
public sealed class HarpyVoiceMimicryBoundUserInterface : BoundUserInterface
{
    [Dependency] private IPrototypeManager _proto = default!;

    private HarpyVoiceMimicryWindow? _window;

    public HarpyVoiceMimicryBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void Open()
    {
        base.Open();

        _window = this.CreateWindow<HarpyVoiceMimicryWindow>();
        _window.OnSpeciesSelected += species => SendMessage(new HarpyVoiceMimicrySelectMessage(species));

        if (EntMan.TryGetComponent<HarpyVoiceMimicryComponent>(Owner, out var comp))
            _window.Populate(_proto, comp);
    }
}
