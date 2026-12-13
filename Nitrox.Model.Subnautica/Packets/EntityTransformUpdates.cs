using System;
using System.Collections.Generic;
using Nitrox.Model.DataStructures;
using Nitrox.Model.DataStructures.Unity;
using Nitrox.Model.Packets;

namespace Nitrox.Model.Subnautica.Packets;

[Serializable]
public class EntityTransformUpdates : Packet
{
    public List<EntityTransformUpdate> Updates { get; }

    public EntityTransformUpdates(List<EntityTransformUpdate> updates)
    {
        Updates = updates;
    }

    public override string ToString()
    {
        return $"[EntityTransformUpdates: {String.Join(" ", Updates)} ]";
    }

    [Serializable]
    public abstract class EntityTransformUpdate
    {
        public NitroxId Id { get; }
        public NitroxVector3 Position { get; }
        public NitroxQuaternion Rotation { get; }

        public EntityTransformUpdate(NitroxId id, NitroxVector3 position, NitroxQuaternion rotation)
        {
            Id = id;
            Position = position;
            Rotation = rotation;
        }
    }

    [Serializable]
    public class RawTransformUpdate : EntityTransformUpdate
    {
        public RawTransformUpdate(NitroxId id, NitroxVector3 position, NitroxQuaternion rotation) : base(id, position, rotation)
        {

        }

        public override string ToString()
        {
            return $"[RawTransformUpdate Id:{Id} Position:{Position} Rotation:{Rotation}]";
        }
    }

    /// <summary>
    ///     State of a swimming creature's motion, see <see cref="SplineTransformUpdate.Flags" />.
    /// </summary>
    [Flags]
    public enum SwimFlags : byte
    {
        None = 0,

        /// <summary>
        ///     The creature chases a point along its path (the game's SplineFollowing is driving).
        /// </summary>
        Driving = 1,

        /// <summary>
        ///     Its rigidbody is kinematic: it does not move by itself.
        /// </summary>
        Frozen = 2,

        /// <summary>
        ///     Its locomotion is off, as on dead creatures: no swimming force.
        /// </summary>
        NoLocomotion = 4,

        /// <summary>
        ///     Sent because the creature started a new path rather than to correct a drift. Used by diagnostics.
        /// </summary>
        NewPath = 8
    }

    /// <summary>
    ///     Everything needed to replay a swimming creature's motion from <see cref="OwnerTime" /> on: its body (position, rotation, velocity,
    ///     acceleration), the path it follows and the point it chases along it.
    /// </summary>
    [Serializable]
    public class SplineTransformUpdate : EntityTransformUpdate
    {
        public NitroxVector3 DestinationPosition { get; }
        public NitroxVector3 DestinationDirection { get; }

        /// <summary>
        ///     Speed of the point the creature chases along its path.
        /// </summary>
        public float Velocity { get; }

        /// <summary>
        ///     Shared real time (see the client's TimeManager.RealTimeElapsed) of this state, so receivers know how far the creature went since.
        /// </summary>
        public double OwnerTime { get; }

        /// <summary>
        ///     Progress (0 to 1) of the point the creature chases along the path.
        /// </summary>
        public float SentinelTime { get; }

        /// <summary>
        ///     The creature's actual velocity (<see cref="Velocity" /> is only the path's speed).
        /// </summary>
        public NitroxVector3 BodyVelocity { get; }

        /// <summary>
        ///     Where the path starts: where the creature stood when it computed it.
        /// </summary>
        public NitroxVector3 PathStart { get; }

        /// <summary>
        ///     Direction the creature faced when it computed the path, which shapes its curve.
        /// </summary>
        public NitroxVector3 PathStartDirection { get; }

        /// <summary>
        ///     Acceleration the creature's locomotion applies until it next looks at the point it chases.
        /// </summary>
        public NitroxVector3 Acceleration { get; }

        /// <summary>
        ///     Speed the creature's locomotion may not exceed.
        /// </summary>
        public float MaxVelocity { get; }

        /// <summary>
        ///     Seconds from <see cref="OwnerTime" /> until the chased point next moves. Far or unseen creatures move it less often.
        /// </summary>
        public float CarrotDelay { get; }

        /// <summary>
        ///     Seconds from the chased point's previous move until <see cref="OwnerTime" />: its next move covers them too.
        /// </summary>
        public float CarrotSinceLast { get; }

        /// <summary>
        ///     Seconds between two moves of the chased point.
        /// </summary>
        public float CarrotInterval { get; }

        public SwimFlags Flags { get; }

        public SplineTransformUpdate(NitroxId id, NitroxVector3 position, NitroxQuaternion rotation, NitroxVector3 destinationPosition, NitroxVector3 destinationDirection, float velocity,
                                     double ownerTime, float sentinelTime, NitroxVector3 bodyVelocity, NitroxVector3 pathStart, NitroxVector3 pathStartDirection, NitroxVector3 acceleration,
                                     float maxVelocity, float carrotDelay, float carrotSinceLast, float carrotInterval, SwimFlags flags) : base(id, position, rotation)
        {
            DestinationPosition = destinationPosition;
            DestinationDirection = destinationDirection;
            Velocity = velocity;
            OwnerTime = ownerTime;
            SentinelTime = sentinelTime;
            BodyVelocity = bodyVelocity;
            PathStart = pathStart;
            PathStartDirection = pathStartDirection;
            Acceleration = acceleration;
            MaxVelocity = maxVelocity;
            CarrotDelay = carrotDelay;
            CarrotSinceLast = carrotSinceLast;
            CarrotInterval = carrotInterval;
            Flags = flags;
        }

        public override string ToString()
        {
            return $"[SplineTransformUpdate Id:{Id} Position:{Position} Rotation:{Rotation} DestinationPosition:{DestinationPosition} DestinationDirection:{DestinationDirection} Velocity:{Velocity} OwnerTime:{OwnerTime:0.000} SentinelTime:{SentinelTime:0.000} BodyVelocity:{BodyVelocity} PathStart:{PathStart} PathStartDirection:{PathStartDirection} Acceleration:{Acceleration} MaxVelocity:{MaxVelocity} CarrotDelay:{CarrotDelay:0.000} CarrotSinceLast:{CarrotSinceLast:0.000} CarrotInterval:{CarrotInterval:0.000} Flags:{Flags} ]";
        }
    }
}
