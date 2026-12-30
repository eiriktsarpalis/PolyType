using PolyType.SourceGenModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace PolyType.ReflectionProvider;

[RequiresUnreferencedCode(ReflectionTypeShapeProvider.RequiresUnreferencedCodeMessage)]
[RequiresDynamicCode(ReflectionTypeShapeProvider.RequiresDynamicCodeMessage)]
internal sealed record PropertySkipPolicyInfo(PropertySkipCondition Condition, Type? CustomPolicyType = null)
{
    public static PropertySkipPolicyInfo? Resolve(MemberInfo member, PropertyShapeAttribute attribute)
    {
        if (attribute is { IsSkipConditionSpecified: true, IsSkipPolicySpecified: true })
        {
            throw new InvalidOperationException($"The member '{member}' cannot specify both SkipCondition and SkipPolicy.");
        }

        if (attribute.SkipPolicy is Type customPolicyType)
        {
            return new(PropertySkipCondition.Never, customPolicyType);
        }

        PropertySkipCondition condition = attribute.SkipCondition;

        if (!Enum.IsDefined(condition))
        {
            throw new InvalidOperationException($"The member '{member}' specifies an invalid PropertySkipCondition '{condition}'.");
        }

        return condition is PropertySkipCondition.Never ? null : new(condition);
    }

    public IPropertySkipPolicy<TProperty>? Create<TProperty>()
    {
        if (CustomPolicyType is not Type policyType)
        {
            return Condition switch
            {
                PropertySkipCondition.Never => null,
                PropertySkipCondition.Always => AlwaysPropertySkipPolicy<TProperty>.Instance,
                PropertySkipCondition.WhenWritingDefault => WhenWritingDefaultPropertySkipPolicy<TProperty>.Instance,
                PropertySkipCondition.WhenWritingNull => WhenWritingNullPropertySkipPolicy<TProperty>.Instance,
                PropertySkipCondition.WhenWriting => WhenWritingPropertySkipPolicy<TProperty>.Instance,
                PropertySkipCondition.WhenReading => WhenReadingPropertySkipPolicy<TProperty>.Instance,
                _ => throw new InvalidOperationException($"The specified value '{Condition}' is not a valid PropertySkipCondition."),
            };
        }

        if (policyType.IsGenericTypeDefinition)
        {
            if (!OpenGenericDerivedTypeResolver.TryResolveOpenGenericDerivedType(
                policyType, typeof(IPropertySkipPolicy<TProperty>), out Type? closedPolicyType, out string? failureReason))
            {
                throw new InvalidOperationException(
                    $"The open generic skip policy '{policyType}' could not be resolved for property type '{typeof(TProperty)}': {failureReason}.");
            }

            policyType = closedPolicyType;
        }

        ConstructorInfo? constructor = policyType.GetConstructor(Type.EmptyTypes);
        if (policyType.IsAbstract || !policyType.CanBeGenericArgument() || policyType.ContainsGenericParameters ||
            !typeof(IPropertySkipPolicy<TProperty>).IsAssignableFrom(policyType) ||
            (!policyType.IsValueType && constructor is null))
        {
            throw new InvalidOperationException(
                $"The type '{policyType}' must be a concrete, closed implementation of IPropertySkipPolicy<{typeof(TProperty)}> with a public parameterless constructor.");
        }

        if (constructor?.SetsRequiredMembers() is not true &&
            policyType.GetSortedTypeHierarchy().SelectMany(t => t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                .Any(m => m is PropertyInfo or FieldInfo && m.IsRequired()))
        {
            throw new InvalidOperationException($"The parameterless constructor for policy '{policyType}' must initialize its required members.");
        }

        ReflectionTypeShapeProvider.ValidateTypeMemberSafety(policyType);
        return (IPropertySkipPolicy<TProperty>)ReflectionHelpers.CreateInstanceNoWrapExceptions(policyType)!;
    }
}
