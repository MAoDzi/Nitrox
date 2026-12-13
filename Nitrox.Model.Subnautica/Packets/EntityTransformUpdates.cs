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

    [Serializable]
    public class SplineTransformUpdate : EntityTransformUpdate
    {
        public NitroxVector3 DestinationPosition { get; }
        public NitroxVector3 DestinationDirection { get; }
        public float Velocity { get; }

        /// <summary>
        ///     Shared real time (see the client's TimeManager.RealTimeElapsed) when the owner computed this path, so receivers know how far it went since.
        /// </summary>
        public double OwnerTime { get; }

        /// <summary>
        ///     Progress (0 to 1) of the point the creature chases along the path, right after the owner computed it.
        /// </summary>
        public float SentinelTime { get; }

        /// <summary>
        ///     The creature's actual velocity when the owner computed the path (<see cref="Velocity" /> is only the path's speed).
        /// </summary>
        public NitroxVector3 BodyVelocity { get; }

        public SplineTransformUpdate(NitroxId id, NitroxVector3 position, NitroxQuaternion rotation, NitroxVector3 destinationPosition, NitroxVector3 destinationDirection, float velocity, double ownerTime, float sentinelTime, NitroxVector3 bodyVelocity) : base(id, position, rotation)
        {
            DestinationPosition = destinationPosition;
            DestinationDirection = destinationDirection;
            Velocity = velocity;
            OwnerTime = ownerTime;
            SentinelTime = sentinelTime;
            BodyVelocity = bodyVelocity;
        }

        public override string ToString()
        {
            return $"[SplineTransformUpdate Id:{Id} Position:{Position} Rotation:{Rotation} DestinationPosition:{DestinationPosition} DestinationDirection:{DestinationDirection} Velocity:{Velocity} OwnerTime:{OwnerTime:0.000} SentinelTime:{SentinelTime:0.000} BodyVelocity:{BodyVelocity} ]";
        }
    }
}
