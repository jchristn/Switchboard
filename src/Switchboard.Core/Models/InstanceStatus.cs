#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using Switchboard.Core.Services;

    /// <summary>
    /// Readiness of this Switchboard instance, returned by <c>GET /instance</c>, <c>POST /instance/drain</c>, and
    /// <c>POST /instance/undrain</c>. Not thread safe; a snapshot.
    /// </summary>
    public class InstanceStatus
    {
        #region Public-Members

        /// <summary>
        /// Current state. Default is <see cref="InstanceStateEnum.Starting"/>.
        /// </summary>
        public InstanceStateEnum State { get; set; } = InstanceStateEnum.Starting;

        /// <summary>
        /// True when the readiness path (<c>/_sb/ready</c>) answers 200.
        /// </summary>
        public bool Ready { get; set; } = false;

        /// <summary>
        /// True when the instance was drained through <c>POST /instance/drain</c>. A drained instance keeps serving
        /// traffic; only readiness changes.
        /// </summary>
        public bool Drained { get; set; } = false;

        /// <summary>
        /// When the state last changed, UTC.
        /// </summary>
        public DateTime ChangedUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public InstanceStatus()
        {
        }

        #endregion
    }
}
