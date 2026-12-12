using Content.Shared.Whitelist;
using Content.Shared._NF.Shipyard.BUI;
using Robust.Shared.Prototypes;
using Robust.Shared.Audio;
using Content.Shared.Paper;

namespace Content.Shared._NF.Shipyard.Components;

public sealed partial class ShipyardConsoleComponent
{
    /// <summary>Who can use this console's drydock.</summary>
    [DataField]
    public EntityWhitelist? ShipSaveWhitelist;

    /// <summary>Triad: who is barred from this console's drydock.</summary>
    [DataField]
    public EntityWhitelist? ShipSaveBlacklist;

    [DataField]
    public EntProtoId<PaperComponent> TaxReportPaper = "PaperTfaTaxReport";

    [DataField]
    public LocId TaxReportLoc = "tfa-paper-ship-tax-text";

    /// <summary>Tax taken from the sale value of items deleted by ship cleaning. 0.35 is 35%.</summary>
    [DataField]
    public float CleanSaleTaxCoefficient = 0.35f;

    [DataField]
    public SoundSpecifier TaxReportPrintSound = new SoundPathSpecifier("/Audio/Machines/printer.ogg");

    /// <summary>Drydock tab state for whoever is using this console.</summary>
    public DrydockTabState CachedDrydock = DrydockTabState.Empty;

    /// <summary>
    /// Account and character the cached drydock state was read for, so a purchase never checks
    /// limits against someone else's berths.
    /// </summary>
    public (Guid Account, int? Character)? CachedDrydockFor;

    /// <summary>Legacy saves the current operator can import.</summary>
    public List<DrydockImportShipInfo> CachedImportables = new();

    /// <summary>
    /// The saves behind the import list, keyed by the client's file id. An import must name one of
    /// these and match its hash, so a client can't swap in other bytes.
    /// </summary>
    public Dictionary<string, Events.DrydockImportCandidate> OfferedImports = new();

    /// <summary>
    /// Account the import list was built for, so the next player at the console can't use it.
    /// </summary>
    public Guid? ImportOfferAccount;

    /// <summary>
    /// Whether an import is running on this console. Blocks a double press from importing one save
    /// twice.
    /// </summary>
    public bool ImportInProgress;
}
