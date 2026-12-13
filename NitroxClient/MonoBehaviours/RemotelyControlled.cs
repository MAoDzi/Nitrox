using NitroxClient.GameLogic;
using NitroxClient.Unity.Smoothing;
using Nitrox.Model.Subnautica.DataStructures;
using RadicalLibrary;
using UnityEngine;
using static Nitrox.Model.Subnautica.Packets.EntityTransformUpdates;

namespace NitroxClient.MonoBehaviours;

public class RemotelyControlled : MonoBehaviour
{
    /// <summary>
    ///     Beyond this gap with the owner's copy, we jump there instead of catching up smoothly.
    /// </summary>
    private const float TELEPORT_DISTANCE = 5f;

    /// <summary>
    ///     Time over which a gap with the owner's copy is closed when following swimming creatures without prediction.
    /// </summary>
    private const float CATCH_UP_TIME = 0.5f;

    /// <summary>
    ///     Time over which the gap between our copy and a new prediction fades out, so that a correction does not make it jump.
    /// </summary>
    private const float BLEND_TIME = 0.3f;

    /// <summary>
    ///     Paths older than this when received are replayed as if this old: past it, prediction is guesswork.
    /// </summary>
    private const float MAX_PATH_AGE = 2f;

    /// <summary>
    ///     Step used to advance the chased point like <see cref="SplineFollowing.ManagedUpdate" /> does at full detail.
    /// </summary>
    private const float SENTINEL_STEP = 1f / 30f;

    private readonly SmoothVector smoothPosition = new SmoothVector();
    private readonly SmoothRotation smoothRotation = new SmoothRotation();
    private readonly PositionHistory history = new();
    private readonly SwimPrediction prediction = new();

    private SwimBehaviour swimBehaviour;
    private WalkBehaviour walkBehaviour;
    private Rigidbody rigidbody;

    /// <summary>
    ///     Without prediction: what remains to move to sit where the owner's copy is, applied little by little.
    /// </summary>
    private Vector3 pendingCorrection;

    /// <summary>
    ///     Sum of every correction applied so far, recorded in <see cref="history" /> to know which part of a measured gap is already closed.
    /// </summary>
    private Vector3 appliedCorrection;

    /// <summary>
    ///     With prediction: where our copy stands relative to the prediction, faded out over <see cref="BLEND_TIME" />.
    /// </summary>
    private Vector3 blend;

    private Vector3 BodyPosition => rigidbody ? rigidbody.position : transform.position;

    public void Awake()
    {
        swimBehaviour = gameObject.GetComponent<SwimBehaviour>();
        walkBehaviour = gameObject.GetComponent<WalkBehaviour>();
        rigidbody = gameObject.GetComponent<Rigidbody>();
    }

    public void FixedUpdate()
    {
        if (swimBehaviour)
        {
            if (prediction.Valid)
            {
                DriveAlongPrediction();
            }
            else
            {
                ApplyPendingCorrection();
            }
            if (SyncClock.TryGetBodyTime(out double bodyTime))
            {
                history.Add(bodyTime, BodyPosition, appliedCorrection);
            }
            return;
        }
        if (walkBehaviour || !rigidbody)
        {
            return;
        }

        smoothPosition.FixedUpdate();
        smoothRotation.FixedUpdate();

        rigidbody.isKinematic = false;
        rigidbody.velocity = MovementHelper.GetCorrectedVelocity(smoothPosition.Current, Vector3.zero, gameObject, EntityPositionBroadcaster.BROADCAST_INTERVAL);
        rigidbody.angularVelocity = MovementHelper.GetCorrectedAngularVelocity(smoothRotation.Current, Vector3.zero, gameObject, EntityPositionBroadcaster.BROADCAST_INTERVAL);
    }

    public void UpdateOrientation(Vector3 position, Quaternion rotation)
    {
        // A plain position to hold, not a motion to replay
        prediction.Invalidate();
        TeleportIfTooFar(position, rotation);

        if (swimBehaviour)
        {
            swimBehaviour.SwimTo(position, 3f);
        }

        Transform selfTransform = transform;

        // Entities can lose their swimBehavior (such as if they get killed).  Keep these up-to-date incase that happens.
        smoothPosition.Current = selfTransform.position;
        smoothRotation.Current = selfTransform.rotation;
        smoothPosition.Target = position;
        smoothRotation.Target = rotation;
    }

    /// <summary>
    ///     A swimming creature's state from its owner: a new path it started, or a correction because it drifted from its prediction.
    /// </summary>
    /// <remarks>
    ///     With prediction, our copy is driven along <see cref="SwimPrediction" />, which every player computes alike from the same state, while
    ///     the game's own path following still turns it like the owner's. The owner sends a new state as soon as its creature drifts from the
    ///     prediction (collisions, the AI's sudden stops, a change in level of detail), so the gap stays about that drift threshold.
    /// </remarks>
    public void ReceiveSwimUpdate(SplineTransformUpdate update)
    {
        bool clocksReady = SyncClock.TryGetBodyTime(out double now) && update.OwnerTime > 0;
        if ((update.Flags & SwimFlags.NewPath) != 0)
        {
            bool measured = clocksReady & history.TrySample(update.OwnerTime, out Vector3 ourPositionThen, out _);
            Vector3 gap = update.Position.ToUnity() - (measured ? ourPositionThen : BodyPosition);
            FishSyncStats.Record(gap.magnitude, clocksReady ? (float)(now - update.OwnerTime) : 0f, measured, prediction.Valid ? blend.magnitude : pendingCorrection.magnitude);
        }
        else
        {
            FishSyncStats.CorrectionReceived();
        }

        if (FishSyncStats.PredictionEnabled && clocksReady && swimBehaviour && !walkBehaviour)
        {
            FollowPrediction(update, now);
            return;
        }

        prediction.Invalidate();
        if (!FishSyncStats.CatchUpEnabled || !swimBehaviour)
        {
            FollowFromOwnPosition(update.PathStart.ToUnity(), update.Rotation.ToUnity(), update.DestinationPosition.ToUnity(), update.DestinationDirection.ToUnity(), update.Velocity);
            return;
        }
        CatchUp(update, now, clocksReady);
    }

    private void FollowPrediction(SplineTransformUpdate update, double now)
    {
        Vector3 shown = BodyPosition;
        prediction.Reset(update, gameObject);
        prediction.AdvanceTo(now);
        Vector3 predicted = prediction.PositionAt(now);
        pendingCorrection = Vector3.zero;
        blend = shown - predicted;
        if (blend.sqrMagnitude > TELEPORT_DISTANCE * TELEPORT_DISTANCE)
        {
            Teleport(predicted, update.Rotation.ToUnity());
            blend = Vector3.zero;
        }

        // The game's path following steers and turns our copy like the owner's: same path, chased point where the owner's is now
        SetOwnerPath(update);
        if (prediction.Driving)
        {
            StartDriving(prediction.Sentinel, update.MaxVelocity);
        }
        else
        {
            swimBehaviour.splineFollowing.Idle();
        }
        if (rigidbody && !rigidbody.isKinematic)
        {
            rigidbody.velocity = prediction.Velocity;
        }
    }

    /// <summary>
    ///     Steers the rigidbody so that it reaches the prediction, plus the fading <see cref="blend" />, at the end of this physics step.
    ///     Going through its velocity keeps collisions and Unity's interpolation working.
    /// </summary>
    private void DriveAlongPrediction()
    {
        if (!SyncClock.TryGetStepEndTime(out double stepEnd))
        {
            return;
        }
        prediction.AdvanceTo(stepEnd);
        blend *= Mathf.Exp(-Time.fixedDeltaTime / BLEND_TIME);
        if (!rigidbody || rigidbody.isKinematic)
        {
            // Held by something else (stasis, a grab)
            return;
        }
        Vector3 target = prediction.PositionAt(stepEnd) + blend;
        Vector3 delta = target - rigidbody.position;
        if (delta.sqrMagnitude > TELEPORT_DISTANCE * TELEPORT_DISTANCE)
        {
            // Stuck behind an obstacle the owner's creature went around
            Teleport(target, transform.rotation);
            rigidbody.velocity = prediction.Velocity;
            return;
        }
        rigidbody.velocity = delta / Time.fixedDeltaTime;
    }

    /// <summary>
    ///     Without prediction: rebuilds the owner's path, moves the chased point to where the owner's is now, measures how far our copy was from
    ///     the owner's at the same instant and closes that gap over <see cref="CATCH_UP_TIME" />. The copy then swims with its own physics.
    /// </summary>
    private void CatchUp(SplineTransformUpdate update, double now, bool clocksReady)
    {
        float pathAge = clocksReady ? Mathf.Clamp((float)(now - update.OwnerTime), 0f, MAX_PATH_AGE) : 0f;
        bool measured = clocksReady & history.TrySample(update.OwnerTime, out Vector3 ourPositionThen, out Vector3 correctionThen);
        Vector3 gap = update.Position.ToUnity() - (measured ? ourPositionThen : BodyPosition);

        // Corrections applied since then already closed part of the gap measured at that instant
        Vector3 missing = measured ? gap - (appliedCorrection - correctionThen) : gap;
        if (missing.sqrMagnitude > TELEPORT_DISTANCE * TELEPORT_DISTANCE)
        {
            Move(missing);
            pendingCorrection = Vector3.zero;
            transform.rotation = update.Rotation.ToUnity();
        }
        else
        {
            pendingCorrection = missing;
        }

        SetOwnerPath(update);
        SplineFollowing spline = swimBehaviour.splineFollowing;
        // The owner's next step of the chased point also covers the time since its previous step
        float sentinelTime = StepSentinel(spline, update.SentinelTime, Mathf.Max(0f, update.CarrotSinceLast));
        StartDriving(AdvanceSentinel(spline, sentinelTime, pathAge), update.MaxVelocity);
        if (rigidbody && FishSyncStats.SyncBodyVelocity)
        {
            // Speed changes are capped by the game: starting the path with another speed than the owner's makes both drift apart
            rigidbody.velocity = update.BodyVelocity.ToUnity();
        }
    }

    /// <summary>
    ///     Behaviour before catching up existed: starts the path from our own position. Kept to compare both (NITROX_FISH_CATCHUP=0).
    /// </summary>
    private void FollowFromOwnPosition(Vector3 currentPosition, Quaternion currentRotation, Vector3 destination, Vector3 destinationDirection, float velocity)
    {
        TeleportIfTooFar(currentPosition, currentRotation);

        if (swimBehaviour)
        {
            // First lines of SwimBehaviour.SwimToInternal
            swimBehaviour.originalTargetPosition = destination;
            swimBehaviour.originalTargetDirection = destinationDirection;
            swimBehaviour.originalVelocity = velocity;
            // Only the useful part of the methods called in SwimBehaviour.SwimToInternal
            swimBehaviour.splineFollowing.GoTo(destination, destinationDirection, velocity);
        }

        if (walkBehaviour)
        {
            walkBehaviour.GoToInternal(destination, destinationDirection, velocity);
        }
    }

    /// <summary>
    ///     <see cref="SplineFollowing.UpdatePath" /> with the owner's start point and direction instead of ours.
    /// </summary>
    private void SetOwnerPath(SplineTransformUpdate update)
    {
        Vector3 destination = update.DestinationPosition.ToUnity();
        Vector3 destinationDirection = update.DestinationDirection.ToUnity();
        swimBehaviour.originalTargetPosition = destination;
        swimBehaviour.originalTargetDirection = destinationDirection;
        swimBehaviour.originalVelocity = update.Velocity;

        SplineFollowing spline = swimBehaviour.splineFollowing;
        spline.targetPosition = destination;
        spline.targetDirection = destinationDirection;
        spline.medianSpeed = update.Velocity;
        spline.p0 = update.PathStart.ToUnity();
        spline.v0 = update.PathStartDirection.ToUnity();
        spline.p1 = destination;
        spline.v1 = destinationDirection;
        float length = Mathf.Clamp(SplineFollowing.ComputeLength(spline.p0, spline.p1, spline.v0, spline.v1), 1f, 50f);
        spline.c0 = spline.p0 + spline.v0 * length / 3f;
        spline.c1 = spline.p1 - spline.v1 * length / 3f;
    }

    /// <summary>
    ///     End of <see cref="SplineFollowing.GoTo" />, with the chased point at <paramref name="sentinelTime" />.
    /// </summary>
    private void StartDriving(float sentinelTime, float maxVelocity)
    {
        SplineFollowing spline = swimBehaviour.splineFollowing;
        spline.sentinelTime = sentinelTime;
        // Our next step must only count time from now on: the time before is already in sentinelTime
        spline.lastUpdateTime = Time.time;
        spline.driving = true;
        spline.locomotion.maxVelocity = maxVelocity;
        BehaviourUpdateUtils.Register(spline);
    }

    /// <summary>
    ///     Moves the carrot along the curve as <see cref="SplineFollowing.ManagedUpdate" /> would have during <paramref name="elapsed" /> seconds.
    /// </summary>
    private static float AdvanceSentinel(SplineFollowing spline, float sentinelTime, float elapsed)
    {
        while (elapsed > 0f && sentinelTime < 1f)
        {
            float step = Mathf.Min(elapsed, SENTINEL_STEP);
            sentinelTime = StepSentinel(spline, sentinelTime, step);
            elapsed -= step;
        }
        return sentinelTime;
    }

    /// <summary>
    ///     One step of the carrot as computed in <see cref="SplineFollowing.ManagedUpdate" />.
    /// </summary>
    public static float StepSentinel(SplineFollowing spline, float sentinelTime, float deltaTime)
    {
        Vector3 curveVelocity = CubicBez.Velocity(spline.p0, spline.p1, spline.c0, spline.c1, sentinelTime);
        return Mathf.Clamp01(sentinelTime + deltaTime * spline.medianSpeed / Mathf.Max(curveVelocity.magnitude, 1f));
    }

    private void ApplyPendingCorrection()
    {
        if (pendingCorrection.sqrMagnitude < 0.0001f)
        {
            return;
        }
        Move(pendingCorrection * Mathf.Min(1f, Time.fixedDeltaTime / CATCH_UP_TIME));
    }

    private void Move(Vector3 offset)
    {
        if (rigidbody)
        {
            rigidbody.position += offset;
        }
        transform.position += offset;
        pendingCorrection -= offset;
        appliedCorrection += offset;
    }

    private void Teleport(Vector3 position, Quaternion rotation)
    {
        if (rigidbody)
        {
            rigidbody.position = position;
            rigidbody.rotation = rotation;
        }
        transform.SetPositionAndRotation(position, rotation);
    }

    public void UpdateKnownSplineUser(Vector3 currentPosition, Quaternion currentRotation, Vector3 destination, Vector3 destinationDirection, float velocity)
    {
        prediction.Invalidate();
        FollowFromOwnPosition(currentPosition, currentRotation, destination, destinationDirection, velocity);
    }

    private void TeleportIfTooFar(Vector3 position, Quaternion rotation)
    {
        Transform selfTransform = transform;

        if ((selfTransform.position - position).sqrMagnitude > TELEPORT_DISTANCE * TELEPORT_DISTANCE)
        {
            selfTransform.position = position;
            selfTransform.rotation = rotation;
        }
    }

    public static RemotelyControlled Ensure(GameObject gameObject)
    {
        if (gameObject.TryGetComponent(out RemotelyControlled remotelyControlled))
        {
            return remotelyControlled;
        }
        if (gameObject.GetComponent<PipeSurfaceFloater>())
        {
            return gameObject.AddComponent<RemotelyControlledPipeFloater>();
        }
        return gameObject.AddComponent<RemotelyControlled>();
    }

    /// <summary>
    ///     Our copy's recent positions on the shared clock, to know where it was when the owner sent an update.
    /// </summary>
    private sealed class PositionHistory
    {
        private const int CAPACITY = 128; // about 2.5 s of physics steps
        private const double MAX_EXTRAPOLATION = 0.1;

        private readonly double[] times = new double[CAPACITY];
        private readonly Vector3[] positions = new Vector3[CAPACITY];
        private readonly Vector3[] corrections = new Vector3[CAPACITY];
        private int count;
        private int next;

        public void Add(double time, Vector3 position, Vector3 correction)
        {
            times[next] = time;
            positions[next] = position;
            corrections[next] = correction;
            next = (next + 1) % CAPACITY;
            if (count < CAPACITY)
            {
                count++;
            }
        }

        public bool TrySample(double time, out Vector3 position, out Vector3 correction)
        {
            position = default;
            correction = default;
            if (count < 2)
            {
                return false;
            }
            int newest = (next - 1 + CAPACITY) % CAPACITY;
            int oldest = (next - count + CAPACITY) % CAPACITY;
            if (time < times[oldest] || time > times[newest] + MAX_EXTRAPOLATION)
            {
                return false;
            }
            if (time >= times[newest])
            {
                // Updates fresher than our last physics step: our position has not changed since
                position = positions[newest];
                correction = corrections[newest];
                return true;
            }
            for (int i = 0; i < count - 1; i++)
            {
                int after = (newest - i + CAPACITY) % CAPACITY;
                int before = (after - 1 + CAPACITY) % CAPACITY;
                if (times[before] <= time)
                {
                    double span = times[after] - times[before];
                    float t = span > 0 ? (float)((time - times[before]) / span) : 0f;
                    position = Vector3.Lerp(positions[before], positions[after], t);
                    correction = Vector3.Lerp(corrections[before], corrections[after], t);
                    return true;
                }
            }
            return false;
        }
    }
}
