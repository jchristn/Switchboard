#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A composable match expression (7.4.0): a group of expressions combined with AND (<see cref="All"/>), OR
    /// (<see cref="Any"/>), or NOT (<see cref="Not"/>), or one leaf <see cref="Condition"/>. Exactly one member is set
    /// on a valid node (<see cref="PolicyValidator"/> reports anything else as <c>InvalidMatchExpression</c>). An endpoint's
    /// <c>Match</c> holds the root; it is combined with the endpoint's flat <c>MatchConditions</c> list by AND.
    /// Evaluated by <see cref="MatchExpressionEvaluator"/>. At most <see cref="PolicyValidator.MaxMatchExpressionDepth"/>
    /// levels and <see cref="PolicyValidator.MaxMatchExpressionNodes"/> nodes. Not thread safe for writes; an expression
    /// that is no longer changed may be evaluated from any number of threads.
    /// </summary>
    public class MatchExpression
    {
        #region Public-Members

        /// <summary>
        /// Expressions that must all hold (AND). Null when this node is not an All group. A valid group has at least one
        /// entry. Default is null.
        /// </summary>
        public List<MatchExpression>? All { get; set; } = null;

        /// <summary>
        /// Expressions of which at least one must hold (OR). Null when this node is not an Any group. A valid group has
        /// at least one entry. Default is null.
        /// </summary>
        public List<MatchExpression>? Any { get; set; } = null;

        /// <summary>
        /// Expression that must not hold (NOT). Null when this node is not a Not group. Default is null.
        /// </summary>
        public MatchExpression? Not { get; set; } = null;

        /// <summary>
        /// Leaf condition. Null when this node is a group. Default is null.
        /// </summary>
        public MatchCondition? Condition { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty node (no member set; not valid until one is).
        /// </summary>
        public MatchExpression()
        {
        }

        /// <summary>
        /// A group whose expressions must all hold.
        /// </summary>
        /// <param name="expressions">Expressions. Null entries are kept (and reported by validation).</param>
        /// <returns>Expression. Never null.</returns>
        public static MatchExpression AllOf(params MatchExpression[] expressions)
        {
            return new MatchExpression { All = new List<MatchExpression>(expressions ?? Array.Empty<MatchExpression>()) };
        }

        /// <summary>
        /// A group of which at least one expression must hold.
        /// </summary>
        /// <param name="expressions">Expressions. Null entries are kept (and reported by validation).</param>
        /// <returns>Expression. Never null.</returns>
        public static MatchExpression AnyOf(params MatchExpression[] expressions)
        {
            return new MatchExpression { Any = new List<MatchExpression>(expressions ?? Array.Empty<MatchExpression>()) };
        }

        /// <summary>
        /// The negation of an expression.
        /// </summary>
        /// <param name="expression">Expression. Cannot be null.</param>
        /// <returns>Expression. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="expression"/> is null.</exception>
        public static MatchExpression NotOf(MatchExpression expression)
        {
            ArgumentNullException.ThrowIfNull(expression);
            return new MatchExpression { Not = expression };
        }

        /// <summary>
        /// A leaf holding one condition.
        /// </summary>
        /// <param name="condition">Condition. Cannot be null.</param>
        /// <returns>Expression. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="condition"/> is null.</exception>
        public static MatchExpression Leaf(MatchCondition condition)
        {
            ArgumentNullException.ThrowIfNull(condition);
            return new MatchExpression { Condition = condition };
        }

        #endregion
    }
}
