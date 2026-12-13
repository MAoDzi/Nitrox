using NitroxClient.GameLogic;
using NitroxClient.Unity.Smoothing;
using RadicalLibrary;
using UnityEngine;

namespace NitroxClient.MonoBehaviours;

public class RemotelyControlled : MonoBehaviour
{
    /// <summary>
    ///     Beyond this gap with the owner's copy, we jump there instead of catching up smoothly.
    /// </summary>
    private const float TELEPORT_DISTANCE = 5f;

    /// <summary>
    ///     Time over which a gap with the owner's copy is closed when following swimming creatures.
    /// </summary>
    private const float CATCH_UP_TIME = 0.5f;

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

    private SwimBehaviour swimBehaviour;
    private WalkBehaviour walkBehaviour;
    private Rigidbody rigidbody;
    private TimeManager timeManager;

    /// <summary>
    ///     What remains to move to sit where the owner's copy is, applied little by little.
    /// </summary>
    private Vector3 pendingCorrection;

    /// <summary>
    ///     Sum of every correction applied so far, recorded in <see cref="history" /> to know which part of a measured gap is already closed.
    /// </summary>
    private Vector3 appliedCorrection;

    public void Awake()
    {
        swimBehaviour = gameObject.GetComponent<SwimBehaviour>();
        walkBehaviour = gameObject.GetComponent<WalkBehaviour>();
        rigidbody = gameObject.GetComponent<Rigidbody>();
        timeManager = this.Resolve<TimeManager>();
    }

    public void FixedUpdate()
    {
        if (swimBehaviour)
        {
            ApplyPendingCorrection();
            history.Add(timeManager.RealTimeElapsed, transform.position, appliedCorrection);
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
    ///     Follows a path the owner's creature started at <paramref name="ownerTime" /> from <paramref name="startPosition" />.
    /// </summary>
    /// <remarks>
    ///     A creature chases a point (the "carrot") moving along a Bézier curve from where it stood to its destination, and
    ///     <see cref="Locomotion" /> caps its speed to the carrot's. Starting the curve from our own, lagging position and ignoring the time
    ///     the update took to arrive left our copy behind for good. Instead we rebuild the owner's curve, move the carrot to where the owner's
    ///     is now, measure how far our copy was from the owner's at the same instant and close that gap over <see cref="CATCH_UP_TIME" />.
    /// </remarks>
    public void UpdateKnownSplineUser(Vector3 startPosition, Quaternion startRotation, Vector3 destination, Vector3 destinationDirection, float velocity, double ownerTime,
                                      float sentinelTime, Vector3 bodyVelocity)
    {
        double now = timeManager.RealTimeElapsed;
        bool clocksReady = now > 0 && ownerTime > 0; // the shared clock reads 0 until the server has sent the time
        float pathAge = clocksReady ? Mathf.Clamp((float)(now - ownerTime), 0f, MAX_PATH_AGE) : 0f;
        bool measured = clocksReady & history.TrySample(ownerTime, out Vector3 ourPositionThen, out Vector3 correctionThen);
        Vector3 gap = startPosition - (measured ? ourPositionThen : transform.position);
        FishSyncStats.Record(gap.magnitude, (float)(now - ownerTime), measured, pendingCorrection.magnitude);

        if (!FishSyncStats.CatchUpEnabled || !swimBehaviour)
        {
            FollowFromOwnPosition(startPosition, startRotation, destination, destinationDirection, velocity);
            return;
        }

        // Corrections applied since then already closed part of the gap measured at that instant
        Vector3 missing = measured ? gap - (appliedCorrection - correctionThen) : gap;
        if (missing.sqrMagnitude > TELEPORT_DISTANCE * TELEPORT_DISTANCE)
        {
            Move(missing);
            pendingCorrection = Vector3.zero;
            transform.rotation = startRotation;
        }
        else
        {
            pendingCorrection = missing;
        }

        FollowOwnerPath(startPosition, startRotation, destination, destinationDirection, velocity, sentinelTime, pathAge);
        if (rigidbody && FishSyncStats.SyncBodyVelocity)
        {
            // Speed changes are capped by the game: starting the path with another speed than the owner's makes both drift apart
            rigidbody.velocity = bodyVelocity;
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
    ///     Same as <see cref="SplineFollowing.GoTo" /> but with the owner's start point and orientation instead of ours, and the carrot moved
    ///     forward by the time elapsed since the owner computed the path.
    /// </summary>
    private void FollowOwnerPath(Vector3 startPosition, Quaternion startRotation, Vector3 destination, Vector3 destinationDirection, float velocity, float sentinelTime,
                                 float pathAge)
    {
        swimBehaviour.originalTargetPosition = destination;
        swimBehaviour.originalTargetDirection = destinationDirection;
        swimBehaviour.originalVelocity = velocity;

        SplineFollowing spline = swimBehaviour.splineFollowing;
        spline.targetPosition = destination;
        spline.targetDirection = destinationDirection;
        spline.medianSpeed = velocity;

        // SplineFollowing.UpdatePath, from the owner's start
        spline.p0 = startPosition;
        spline.v0 = startRotation * Vector3.forward;
        spline.p1 = destination;
        spline.v1 = destinationDirection;
        float length = Mathf.Clamp(SplineFollowing.ComputeLength(spline.p0, spline.p1, spline.v0, spline.v1), 1f, 50f);
        spline.c0 = spline.p0 + spline.v0 * length / 3f;
        spline.c1 = spline.p1 - spline.v1 * length / 3f;
        spline.sentinelTime = AdvanceSentinel(spline, sentinelTime, pathAge);
        // Our next step must only count time from now on: the owner's pause before this path is already in sentinelTime
        spline.lastUpdateTime = Time.time;

        spline.driving = true;
        spline.locomotion.maxVelocity = velocity;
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

    public void UpdateKnownSplineUser(Vector3 currentPosition, Quaternion currentRotation, Vector3 destination, Vector3 destinationDirection, float velocity)
    {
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
