#nullable enable

namespace Switchboard.Core.Scripting
{
    /// <summary>
    /// What runs the scripts in <c>Scripting</c>, as the daemon and the management API see it. The
    /// <c>Switchboard.Scripting</c> package implements it. Implementations must be thread safe. Added in 7.5.0.
    /// </summary>
    public interface IScriptHost
    {
        /// <summary>
        /// The state of the interpreters and scripts now.
        /// </summary>
        /// <returns>Status. Never null.</returns>
        ScriptingStatus GetStatus();
    }
}
