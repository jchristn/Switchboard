#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// The <see cref="ResponseRuleActionEnum.Template"/> action of a response rule (7.4.0): answer as Switchboard answers its
    /// own errors, with the global <c>ErrorResponses</c> template for the status when one is configured, else the standard
    /// JSON error body.
    /// </summary>
    public class ResponseRuleTemplate
    {
        #region Public-Members

        /// <summary>
        /// Status code sent. Zero (the default) keeps the origin's status, which the rule's <c>Match.StatusCodes</c> must
        /// then keep within 400-599 (validation). Otherwise minimum 400, maximum 599; values in between are clamped.
        /// </summary>
        public int StatusCode
        {
            get => _StatusCode;
            set => _StatusCode = value <= 0 ? 0 : Math.Clamp(value, 400, 599);
        }

        #endregion

        #region Private-Members

        private int _StatusCode = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ResponseRuleTemplate()
        {
        }

        #endregion
    }
}
