using Nitrox.Model.Subnautica.DataStructures;
using RadicalLibrary;
using UnityEngine;
using static Nitrox.Model.Subnautica.Packets.EntityTransformUpdates;

namespace NitroxClient.MonoBehaviours;

/// <summary>
///     Where a swimming creature is going to be, computed alike by its owner and by every other player from the last state the owner sent.
/// </summary>
/// <remarks>
///     Replays the game's own swimming, as decompiled: <see cref="SplineFollowing.ManagedUpdate" /> moves a point (the carrot) along a Bézier
///     curve at the pace of the creature's level of detail, <see cref="Locomotion.GoTo" /> turns it into an acceleration and the physics engine
///     integrates it along with <see cref="WorldForces" />' gravity and drag. Steps fall at fixed times after the state's, so that every player
///     gets the same numbers. Collisions and the AI's other moves are not predicted: the owner compares its creature with this prediction and
///     sends a new state when they drift apart (see <see cref="EntityPositionBroadcaster" />).
/// </remarks>
public sealed class SwimPrediction
{
    /// <summary>
    ///     Longest time replayed at once. Older states are anomalies (the owner sends one at least on every drift), not worth a long loop.
    /// </summary>
    private const double MAX_ADVANCE = 3;

    // Creature constants. Every player reads them from its own copy, which comes from the same prefab.
    private float step;
    private float maxAcceleration;
    private float lookAhead;
    private float targetRange;
    private bool canMoveAboveWater;
    private bool handleGravity;
    private bool handleDrag;
    private bool aboveWaterOverride;
    private float aboveWaterGravity;
    private float underwaterGravity;
    private float aboveWaterDrag;
    private float underwaterDrag;
    private float waterDepth;
    private float bodyDrag;
    private Vector3 engineGravity;

    // Body
    private double time;
    private Vector3 position;
    private Vector3 velocity;
    private Vector3 acceleration;
    private bool frozen;
    private bool locomotionOn;

    // Path and chased point
    private Vector3 p0;
    private Vector3 p1;
    private Vector3 c0;
    private Vector3 c1;
    private float sentinel;
    private float medianSpeed;
    private float maxVelocity;
    private bool driving;
    private double nextCarrotTime;
    private double lastCarrotTime;
    private float carrotInterval;

    public bool Valid { get; private set; }
    public bool Driving => driving;
    public bool Frozen => frozen;
    public float Sentinel => sentinel;
    public Vector3 Velocity => frozen ? Vector3.zero : velocity;
    public Vector3 Destination => p1;
    public float TargetRange => targetRange;

    /// <summary>
    ///     Starts over from a state the owner sent. <paramref name="creature" /> is our own copy of it, for its constants.
    /// </summary>
    public void Reset(SplineTransformUpdate update, GameObject creature)
    {
        ReadConstants(creature);

        time = update.OwnerTime;
        position = update.Position.ToUnity();
        velocity = update.BodyVelocity.ToUnity();
        acceleration = update.Acceleration.ToUnity();
        frozen = (update.Flags & SwimFlags.Frozen) != 0;
        locomotionOn = (update.Flags & SwimFlags.NoLocomotion) == 0;

        // SplineFollowing.UpdatePath
        p0 = update.PathStart.ToUnity();
        p1 = update.DestinationPosition.ToUnity();
        Vector3 v0 = update.PathStartDirection.ToUnity();
        Vector3 v1 = update.DestinationDirection.ToUnity();
        float length = Mathf.Clamp(SplineFollowing.ComputeLength(p0, p1, v0, v1), 1f, 50f);
        c0 = p0 + v0 * length / 3f;
        c1 = p1 - v1 * length / 3f;
        sentinel = update.SentinelTime;
        medianSpeed = update.Velocity;
        maxVelocity = update.MaxVelocity;
        driving = (update.Flags & SwimFlags.Driving) != 0;
        nextCarrotTime = time + update.CarrotDelay;
        lastCarrotTime = time - update.CarrotSinceLast;
        carrotInterval = Mathf.Max(update.CarrotInterval, 0.005f);

        Valid = true;
    }

    public void Invalidate()
    {
        Valid = false;
    }

    /// <summary>
    ///     Runs the physics steps up to <paramref name="targetTime" />.
    /// </summary>
    public void AdvanceTo(double targetTime)
    {
        if (!Valid)
        {
            return;
        }
        if (targetTime - time > MAX_ADVANCE)
        {
            time = targetTime - MAX_ADVANCE;
        }
        while (time + step <= targetTime)
        {
            Step();
        }
    }

    /// <summary>
    ///     Position at <paramref name="atTime" />, within a step of the last one run.
    /// </summary>
    public Vector3 PositionAt(double atTime)
    {
        return frozen ? position : position + velocity * (float)(atTime - time);
    }

    private void ReadConstants(GameObject creature)
    {
        Locomotion locomotion = creature.GetComponent<Locomotion>();
        SplineFollowing spline = creature.GetComponent<SplineFollowing>();
        WorldForces worldForces = creature.GetComponent<WorldForces>();
        Rigidbody body = creature.GetComponent<Rigidbody>();

        step = Time.fixedDeltaTime;
        maxAcceleration = locomotion ? locomotion.maxAcceleration : 0f;
        canMoveAboveWater = locomotion && locomotion.canMoveAboveWater;
        lookAhead = spline ? spline.lookAhead : 1f;
        targetRange = spline ? spline.targetRange : 1f;

        bool forces = worldForces && worldForces.enabled;
        handleGravity = forces && worldForces.handleGravity;
        handleDrag = forces && worldForces.handleDrag;
        aboveWaterOverride = forces && worldForces.aboveWaterOverride;
        aboveWaterGravity = forces ? worldForces.aboveWaterGravity : 0f;
        underwaterGravity = forces ? worldForces.underwaterGravity : 0f;
        aboveWaterDrag = forces ? worldForces.aboveWaterDrag : 0f;
        underwaterDrag = forces ? worldForces.underwaterDrag : 0f;
        waterDepth = forces ? worldForces.waterDepth : 0f;

        bodyDrag = body ? body.drag : 0f;
        engineGravity = body && body.useGravity ? Physics.gravity : Vector3.zero;
    }

    private void Step()
    {
        if (frozen)
        {
            time += step;
            return;
        }
        if (driving && locomotionOn)
        {
            UpdateCarrot();
        }

        // Locomotion.ManagedFixedUpdate and WorldForces.DoFixedUpdate add these forces before the physics step
        Vector3 force = engineGravity;
        if (locomotionOn && (position.y < 0f || canMoveAboveWater))
        {
            force += acceleration;
        }
        if (handleGravity)
        {
            force += GravityAt(position.y);
        }
        float drag = handleDrag ? DragAt(position.y) : bodyDrag;

        // PhysX: forces first, then linear damping, then the move
        velocity = (velocity + force * step) * Mathf.Max(0f, 1f - drag * step);
        position += velocity * step;
        time += step;
    }

    /// <summary>
    ///     <see cref="SplineFollowing.ManagedUpdate" /> then <see cref="Locomotion.GoTo" />, once per physics step instead of once per frame.
    /// </summary>
    private void UpdateCarrot()
    {
        if ((p1 - position).sqrMagnitude < targetRange * targetRange)
        {
            // The game calls Idle once there
            driving = false;
            acceleration = Vector3.zero;
            return;
        }
        if (time < nextCarrotTime)
        {
            return;
        }
        float elapsed = (float)(time - lastCarrotTime);
        lastCarrotTime = time;
        while (nextCarrotTime <= time)
        {
            nextCarrotTime += carrotInterval;
        }

        Vector3 curveVelocity = CubicBez.Velocity(p0, p1, c0, c1, sentinel);
        sentinel = Mathf.Clamp01(sentinel + elapsed * medianSpeed / Mathf.Max(curveVelocity.magnitude, 1f));
        Vector3 carrot = CubicBez.Interp(p0, p1, c0, c1, sentinel);

        Vector3 targetVelocity = Locomotion.Derive(position, carrot, maxVelocity, lookAhead * 0.5f);
        acceleration = Locomotion.Derive(velocity, targetVelocity, maxAcceleration, 0.1f);
    }

    /// <summary>
    ///     <see cref="WorldForces.GetGravityAtHeight" />
    /// </summary>
    private Vector3 GravityAt(float y)
    {
        if (aboveWaterOverride)
        {
            return new Vector3(0f, -aboveWaterGravity, 0f);
        }
        float t = -(y - waterDepth) * 10f;
        return new Vector3(0f, -Mathf.Lerp(aboveWaterGravity, underwaterGravity, t), 0f);
    }

    /// <summary>
    ///     <see cref="WorldForces.GetDragAtHeight" />
    /// </summary>
    private float DragAt(float y)
    {
        return y >= waterDepth || aboveWaterOverride ? aboveWaterDrag : underwaterDrag;
    }
}
