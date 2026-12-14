#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Evaluates composable match expressions (<see cref="MatchExpression"/>, 7.4.0) against a request. Leaves go
    /// through <see cref="MatchConditionEvaluator.Evaluate"/>, so regular expressions and CIDR lists are built once per
    /// distinct value and cached. Groups short-circuit: an All group stops at the first entry that does not hold, an Any
    /// group at the first that does. Usable on its own (for example by an embedding host's decision hook); the gateway
    /// uses it for an endpoint's <c>Match</c>. Stateless and thread-safe.
    /// </summary>
    public static class MatchExpressionEvaluator
    {
        #region Public-Methods

        /// <summary>
        /// Evaluate an expression. A node that is not valid (no member set, or more than one) never holds, and an empty
        /// All group holds while an empty Any group does not (validation rejects both). Nesting deeper than
        /// <see cref="PolicyValidator.MaxMatchExpressionDepth"/> does not hold, so an expression that bypassed validation
        /// cannot exhaust the stack.
        /// </summary>
        /// <param name="expression">Expression; null always holds.</param>
        /// <param name="facts">Request facts; null fails every leaf condition.</param>
        /// <returns>True if the expression holds.</returns>
        public static bool Evaluate(MatchExpression? expression, RequestFacts? facts)
        {
            if (expression == null) return true;
            return Evaluate(expression, facts, 1);
        }

        /// <summary>
        /// Evaluate an endpoint's conditions as routing does: every flat condition and the expression must hold (AND).
        /// </summary>
        /// <param name="conditions">Flat conditions; null or empty holds.</param>
        /// <param name="expression">Expression; null holds.</param>
        /// <param name="facts">Request facts; null fails every condition.</param>
        /// <returns>True if both hold.</returns>
        public static bool Matches(IEnumerable<MatchCondition>? conditions, MatchExpression? expression, RequestFacts? facts)
        {
            if (!MatchConditionEvaluator.All(conditions, facts)) return false;
            return Evaluate(expression, facts);
        }

        /// <summary>
        /// Count the nodes (groups and leaves) of an expression and its depth (the root is level 1). Null children count
        /// as nodes. Counting stops past <see cref="PolicyValidator.MaxMatchExpressionDepth"/> plus one level.
        /// </summary>
        /// <param name="expression">Expression; null has no nodes and depth 0.</param>
        /// <param name="nodes">Node count.</param>
        /// <param name="depth">Deepest level.</param>
        public static void Measure(MatchExpression? expression, out int nodes, out int depth)
        {
            nodes = 0;
            depth = 0;
            if (expression == null) return;
            Measure(expression, 1, ref nodes, ref depth);
        }

        #endregion

        #region Private-Methods

        private static bool Evaluate(MatchExpression? node, RequestFacts? facts, int level)
        {
            if (node == null || level > PolicyValidator.MaxMatchExpressionDepth) return false;
            if (MemberCount(node) != 1) return false;

            if (node.Condition != null) return MatchConditionEvaluator.Evaluate(node.Condition, facts);

            if (node.Not != null) return !Evaluate(node.Not, facts, level + 1);

            if (node.All != null)
            {
                foreach (MatchExpression child in node.All)
                {
                    if (!Evaluate(child, facts, level + 1)) return false;
                }
                return true;
            }

            if (node.Any != null)
            {
                foreach (MatchExpression child in node.Any)
                {
                    if (Evaluate(child, facts, level + 1)) return true;
                }
                return false;
            }

            return false;
        }

        private static void Measure(MatchExpression? node, int level, ref int nodes, ref int depth)
        {
            nodes++;
            if (level > depth) depth = level;
            if (node == null || level > PolicyValidator.MaxMatchExpressionDepth) return;
            if (node.Not != null) Measure(node.Not, level + 1, ref nodes, ref depth);
            if (node.All != null)
                foreach (MatchExpression child in node.All) Measure(child, level + 1, ref nodes, ref depth);
            if (node.Any != null)
                foreach (MatchExpression child in node.Any) Measure(child, level + 1, ref nodes, ref depth);
        }

        internal static int MemberCount(MatchExpression node)
        {
            int count = 0;
            if (node.All != null) count++;
            if (node.Any != null) count++;
            if (node.Not != null) count++;
            if (node.Condition != null) count++;
            return count;
        }

        #endregion
    }
}
