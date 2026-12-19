using Content.Shared.Actions;
using Content.Shared.Movement.Systems;
using Content.Shared.Damage.Systems;
using Content.Shared._EE.Flight.Events;
using Content.Shared.Standing;
using Content.Shared.Bed.Sleep;
using Content.Shared.Climbing.Components;
using Content.Shared.Climbing.Systems;
using Content.Shared.Cuffs.Components;
using Content.Shared.Damage.Components;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mobs;
using Content.Shared.Popups;
using Content.Shared.Stunnable;
using Content.Shared.StepTrigger.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable.Components;
using Content.Shared.Zombies;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Network;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;

namespace Content.Shared._EE.Flight;

public abstract class SharedFlightSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedActionsSystem _actionsSystem = default!;
    [Dependency] private StaminaSystem _stamina = default!;
    [Dependency] private MovementSpeedModifierSystem _movementSpeed = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedPopupSystem _popupSystem = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private ClimbSystem _climb = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedGunSystem _gun = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<FlightComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<FlightComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<FlightComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshMoveSpeed);
        SubscribeLocalEvent<FlightComponent, RefreshFrictionModifiersEvent>(OnRefreshFrictionModifiers);
        SubscribeLocalEvent<FlightComponent, RefreshWeightlessModifiersEvent>(OnRefreshWeightlessModifiers);

        SubscribeLocalEvent<FlightComponent, ToggleFlightEvent>(OnToggleFlight);
        SubscribeLocalEvent<FlightComponent, FlightDoAfterEvent>(OnFlightDoAfter);
        SubscribeLocalEvent<FlightComponent, MobStateChangedEvent>(OnMobStateChangedEvent);
        SubscribeLocalEvent<FlightComponent, EntityZombifiedEvent>(OnZombified);
        SubscribeLocalEvent<FlightComponent, KnockedDownEvent>(OnKnockedDown);
        SubscribeLocalEvent<FlightComponent, StunnedEvent>(OnStunned);
        SubscribeLocalEvent<FlightComponent, SleepStateChangedEvent>(OnSleep);
        SubscribeLocalEvent<FlightComponent, StepTriggerAttemptEvent>(OnStepTriggerAttempt);
        SubscribeLocalEvent<FlightComponent, PreventCollideEvent>(OnPreventCollide);
        SubscribeLocalEvent<FlightComponent, GunRefreshModifiersEvent>(OnGunRefreshModifiers);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient)
            return;

        var query = EntityQueryEnumerator<FlightComponent>();
        while (query.MoveNext(out var uid, out var component))
        {
            if (!component.IsCurrentlyFlying)
                continue;

            component.TimeUntilFlap -= frameTime;

            if (component.TimeUntilFlap > 0f)
                continue;

            _audio.PlayPvs(component.FlapSound, uid);
            component.TimeUntilFlap = component.FlapInterval;
        }
    }
    #region Query Functions

    public bool IsFlying(Entity<FlightComponent?> entity)
    {
        if (!Resolve(entity, ref entity.Comp, false))
            return false;

        return entity.Comp.IsCurrentlyFlying;
    }

    #endregion


    #region Core Functions

    public void ToggleActive(Entity<FlightComponent> ent, bool active)
    {
        ent.Comp.IsCurrentlyFlying = active;
        ent.Comp.TimeUntilFlap = 0f;
        _actionsSystem.SetToggled(ent.Comp.ToggleActionEntity, ent.Comp.IsCurrentlyFlying);
        if (active)
            _stamina.TryTakeStamina(ent.Owner, ent.Comp.InitialStaminaCost);
        else
            ClimbOverlapping(ent);

        _physics.RegenerateContacts(ent.Owner);
        _stamina.ToggleStaminaDrain(ent, ent.Comp.StaminaDrainRate, active, false);

        _movementSpeed.RefreshMovementSpeedModifiers(ent);
        _movementSpeed.RefreshFrictionModifiers(ent);
        _movementSpeed.RefreshWeightlessModifiers(ent);

        Dirty(ent, ent.Comp);

        foreach (var held in _hands.EnumerateHeld(ent.Owner))
        {
            if (TryComp<GunComponent>(held, out var gun))
                _gun.RefreshModifiers((held, gun), ent.Owner);
        }
    }

    private bool CanFly(EntityUid uid, FlightComponent component)
    {
        if (TryComp<StandingStateComponent>(uid, out var standing) && _standing.IsDown(uid, standing))
        {
            _popupSystem.PopupClient(Loc.GetString("no-flight-while-down"), uid, uid, PopupType.Small);
            return false;
        }

        if (TryComp<CuffableComponent>(uid, out var cuffableComp) && !cuffableComp.CanStillInteract)
        {
            _popupSystem.PopupClient(Loc.GetString("no-flight-while-restrained"), uid, uid, PopupType.Small);
            return false;
        }

        if (HasComp<ZombieComponent>(uid))
        {
            _popupSystem.PopupClient(Loc.GetString("no-flight-while-zombified"), uid, uid, PopupType.Small);
            return false;
        }

        // Got to have stamina to fly
        if (!TryComp<StaminaComponent>(uid, out var stam))
            return false;

        if (stam.StaminaDamage + component.InitialStaminaCost >= stam.CritThreshold)
        {
            _popupSystem.PopupClient(Loc.GetString("no-flight-exhausted"), uid, uid, PopupType.MediumCaution);
            return false;
        }

        // All preflight checks complete, ready for take-off!
        return true;
    }

    private void ClimbOverlapping(EntityUid uid)
    {
        foreach (var other in _lookup.GetEntitiesIntersecting(uid, LookupFlags.Static))
        {
            if (!HasComp<ClimbableComponent>(other))
                continue;

            _climb.ForciblySetClimbing(uid, other);
            return;
        }
    }

    #endregion

    #region Events
    private void OnStartup(EntityUid uid, FlightComponent component, ComponentStartup args)
    {
        _actionsSystem.AddAction(uid, ref component.ToggleActionEntity, component.ToggleAction);
    }

    private void OnShutdown(EntityUid uid, FlightComponent component, ComponentShutdown args)
    {
        _actionsSystem.RemoveAction(uid, component.ToggleActionEntity);
    }
    private void OnRefreshMoveSpeed(EntityUid uid, FlightComponent component, RefreshMovementSpeedModifiersEvent args)
    {
        if (!component.IsCurrentlyFlying) // If we're not flying, don't apply flying's modifier
            return;

        args.ModifySpeed(component.SpeedModifier, component.SpeedModifier);
    }

    // DeltaV - Since we use the new movement system and EE doesn't, we got to also apply friction modifiers.
    private void OnRefreshFrictionModifiers(Entity<FlightComponent> ent, ref RefreshFrictionModifiersEvent args)
    {
        if (!ent.Comp.IsCurrentlyFlying) // If we're not flying, don't apply flying's modifier
            return;

        args.ModifyFriction(ent.Comp.FrictionModifier, ent.Comp.FrictionModifier);
        args.ModifyAcceleration(ent.Comp.AccelerationModifer);
    }

    private void OnRefreshWeightlessModifiers(Entity<FlightComponent> ent, ref RefreshWeightlessModifiersEvent args)
    {
        if (!ent.Comp.IsCurrentlyFlying) // If we're not flying, don't apply flying's modifier
            return;

        //args.ModifyFriction(ent.Comp.FrictionModifier, ent.Comp.FrictionModifier);
        args.ModifyAcceleration(ent.Comp.AccelerationModifer);
    }

    private void OnToggleFlight(EntityUid uid, FlightComponent component, ToggleFlightEvent args)
    {
        // If the user isnt flying, we check for conditionals and initiate a doafter.
        if (!component.IsCurrentlyFlying)
        {
            if (!CanFly(uid, component))
                return;

            var doAfterArgs = new DoAfterArgs(EntityManager,
            uid, component.ActivationDelay,
            new FlightDoAfterEvent(), uid, target: uid)
            {
                BlockDuplicate = true,
                BreakOnMove = false,
                BreakOnDamage = false,
                NeedHand = true
            };

            if (!_doAfter.TryStartDoAfter(doAfterArgs))
                return;
        }
        else
            ToggleActive((uid, component), false);
    }

    private void OnFlightDoAfter(EntityUid uid, FlightComponent component, FlightDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled)
            return;

        ToggleActive((uid, component), true);
        args.Handled = true;
    }

    private void OnMobStateChangedEvent(EntityUid uid, FlightComponent component, MobStateChangedEvent args)
    {
        if (!component.IsCurrentlyFlying || args.NewMobState is not (MobState.Critical or MobState.Dead))
            return;

        ToggleActive((args.Target, component), false);
    }

    private void OnZombified(EntityUid uid, FlightComponent component, ref EntityZombifiedEvent args)
    {
        if (!component.IsCurrentlyFlying)
            return;

        ToggleActive((args.Target, component), false);

        if (!TryComp<StaminaComponent>(uid, out var stamina))
            return;

        Dirty(uid, stamina);
    }

    private void OnKnockedDown(EntityUid uid, FlightComponent component, ref KnockedDownEvent args)
    {
        if (!component.IsCurrentlyFlying)
            return;

        ToggleActive((uid, component), false);
    }

    private void OnStunned(EntityUid uid, FlightComponent component, ref StunnedEvent args)
    {
        if (!component.IsCurrentlyFlying)
            return;

        ToggleActive((uid, component), false);
    }

    private void OnSleep(EntityUid uid, FlightComponent component, ref SleepStateChangedEvent args)
    {
        if (!component.IsCurrentlyFlying || !args.FellAsleep)
            return;

        ToggleActive((uid, component), false);
        if (!TryComp<StaminaComponent>(uid, out var stamina))
            return;

        Dirty(uid, stamina);
    }
    private void OnStepTriggerAttempt(Entity<FlightComponent> ent, ref StepTriggerAttemptEvent args)
    {
        if (ent.Comp.IsCurrentlyFlying)
            args.Cancelled = true;
    }

    private void OnPreventCollide(Entity<FlightComponent> ent, ref PreventCollideEvent args)
    {
        if (ent.Comp.IsCurrentlyFlying
            && args.OurFixture.Hard
            && args.OtherFixture.Hard
            && HasComp<ClimbableComponent>(args.OtherEntity))
            args.Cancelled = true;
    }

    private void OnGunRefreshModifiers(Entity<FlightComponent> ent, ref GunRefreshModifiersEvent args)
    {
        if (!ent.Comp.IsCurrentlyFlying)
            return;

        if (TryComp<WieldableComponent>(args.Gun, out var wieldable) && wieldable.Wielded)
        {
            args.MinAngle += ent.Comp.FlyingMinAngle;
            args.MaxAngle += ent.Comp.FlyingMaxAngle;
            args.AngleIncrease += ent.Comp.FlyingAngleIncrease;
            args.AngleDecay += ent.Comp.FlyingAngleDecay;
        }
    }

    #endregion
}
public sealed partial class ToggleFlightEvent : InstantActionEvent { }
