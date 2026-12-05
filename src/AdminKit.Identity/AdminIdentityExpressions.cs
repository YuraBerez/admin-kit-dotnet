using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace AdminKit;

/// <summary>Small expression helpers of the store and the registration.</summary>
internal static class AdminIdentityExpressions
{
    /// <summary>The name that <see cref="MembersRead"/> gives for an <c>EF.Property</c> call with a name that is not a constant.</summary>
    public const string UnknownMember = "*";

    private static readonly MethodInfo StartsWithMethod = typeof(string).GetMethod(nameof(string.StartsWith), [typeof(string)])!;

    /// <summary>
    /// A value as a captured variable, so that EF Core sends it as a query parameter (not as a
    /// constant in the SQL text).
    /// </summary>
    public static Expression Parameter(object? value, Type type) =>
        Expression.Convert(Expression.Field(Expression.Constant(new Box(value)), nameof(Box.Value)), type);

    /// <summary><c>member != null &amp;&amp; member.StartsWith(prefix)</c>.</summary>
    public static Expression StartsWith(Expression member, string prefix) =>
        Expression.AndAlso(
            Expression.NotEqual(member, Expression.Constant(null, typeof(string))),
            Expression.Call(member, StartsWithMethod, Parameter(prefix, typeof(string))));

    /// <summary>The members of the parameter of <paramref name="lambda"/> that it reads (also inside a nested lambda, and through <c>EF.Property</c>).</summary>
    public static IReadOnlySet<string> MembersRead(LambdaExpression lambda)
    {
        var visitor = new MemberVisitor(lambda.Parameters[0]);
        visitor.Visit(lambda.Body);
        return visitor.Members;
    }

    /// <summary>The member of a plain member access on the parameter (<c>u =&gt; u.Name</c>), or null.</summary>
    public static MemberExpression? PlainMember(LambdaExpression lambda)
    {
        var body = lambda.Body;
        while (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
        {
            body = convert.Operand;
        }

        return body is MemberExpression { Member: PropertyInfo or FieldInfo } member && Unwrap(member.Expression) == lambda.Parameters[0]
            ? member
            : null;
    }

    /// <summary>The lambda <c>u =&gt; member</c> for a member, on a new parameter.</summary>
    public static LambdaExpression Lambda(Type userType, MemberExpression member)
    {
        var user = Expression.Parameter(userType, "u");
        return Expression.Lambda(Expression.MakeMemberAccess(user, member.Member), user);
    }

    private static Expression? Unwrap(Expression? expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } unary)
        {
            expression = unary.Operand;
        }

        return expression;
    }

    private sealed class Box(object? value)
    {
        public readonly object? Value = value;
    }

    private sealed class MemberVisitor(ParameterExpression user) : ExpressionVisitor
    {
        public HashSet<string> Members { get; } = new(StringComparer.Ordinal);

        protected override Expression VisitMember(MemberExpression node)
        {
            if (Unwrap(node.Expression) == user)
            {
                Members.Add(node.Member.Name);
            }

            return base.VisitMember(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            // EF.Property<T>(u, "Name") reads a member without a member access.
            if (node.Method.DeclaringType == typeof(EF) && node.Method.Name == nameof(EF.Property) && node.Arguments.Count == 2 && Unwrap(node.Arguments[0]) == user)
            {
                Members.Add(node.Arguments[1] is ConstantExpression { Value: string name } ? name : UnknownMember);
            }

            return base.VisitMethodCall(node);
        }
    }
}
