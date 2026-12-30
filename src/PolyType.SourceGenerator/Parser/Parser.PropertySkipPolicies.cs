using Microsoft.CodeAnalysis;
using PolyType.Roslyn;
using PolyType.Roslyn.Helpers;
using PolyType.SourceGenerator.Helpers;
using PolyType.SourceGenerator.Model;

namespace PolyType.SourceGenerator;

public sealed partial class Parser
{
    private PropertySkipPolicyModel? ParsePropertySkipPolicy(ISymbol member, ITypeSymbol propertyType)
    {
        if (_propertySkipPolicies.TryGetValue(member, out PropertySkipPolicyModel? result))
        {
            return result;
        }

        result = ParseCore();
        _propertySkipPolicies.Add(member, result);
        return result;

        PropertySkipPolicyModel? ParseCore()
        {
            AttributeData? attribute = member.GetAttribute(_knownSymbols.PropertyShapeAttribute);
            bool hasCondition = false;
            bool hasPolicy = false;
            PropertySkipCondition condition = PropertySkipCondition.Never;
            ITypeSymbol? configuredPolicyType = null;

            if (attribute is not null)
            {
                foreach (KeyValuePair<string, TypedConstant> argument in attribute.NamedArguments)
                {
                    switch (argument.Key)
                    {
                        case "SkipCondition":
                            hasCondition = true;
                            condition = (PropertySkipCondition)(int)argument.Value.Value!;
                            break;
                        case "SkipPolicy":
                            hasPolicy = true;
                            configuredPolicyType = argument.Value.Value as ITypeSymbol;
                            break;
                    }
                }
            }

            if (hasCondition && hasPolicy)
            {
                return ReportInvalid("SkipCondition and SkipPolicy cannot both be specified");
            }

            if (configuredPolicyType is not null)
            {
                if (configuredPolicyType is not INamedTypeSymbol customPolicyType)
                {
                    return ReportInvalid("the policy must be a named type implementing IPropertySkipPolicy<TProperty>");
                }

                if (customPolicyType.IsUnboundGenericType)
                {
                    INamedTypeSymbol targetPolicy = _knownSymbols.PropertySkipPolicyType!.Construct(propertyType);
                    if (!TryResolveOpenGenericDerivedType(customPolicyType, targetPolicy,
                        out INamedTypeSymbol? closedPolicyType, out OpenGenericResolutionFailure? failure, out string? failureDetail))
                    {
                        return ReportInvalid($"the open generic skip policy '{customPolicyType.ToDisplayString()}' could not be resolved for property type '{propertyType.ToDisplayString()}': {FormatOpenGenericFailureReason(failure.Value, failureDetail)}");
                    }

                    customPolicyType = closedPolicyType;
                }

                if (customPolicyType.IsAbstract ||
                    !IsSupportedType(customPolicyType) || !IsAccessibleSymbol(customPolicyType) ||
                    !customPolicyType.AllInterfaces.Any(implemented =>
                        SymbolEqualityComparer.Default.Equals(implemented.OriginalDefinition, _knownSymbols.PropertySkipPolicyType) &&
                        SymbolEqualityComparer.Default.Equals(implemented.TypeArguments[0], propertyType)))
                {
                    return ReportInvalid("the policy must be a concrete, closed, accessible implementation of IPropertySkipPolicy<TProperty> for the property's exact type");
                }

                IMethodSymbol? constructor = customPolicyType.InstanceConstructors.FirstOrDefault(ctor =>
                    ctor is { DeclaredAccessibility: Accessibility.Public, Parameters: [] });

                if (constructor is null)
                {
                    return ReportInvalid("the policy must have a public parameterless constructor");
                }

                if (!constructor.HasSetsRequiredMembersAttribute())
                {
                    for (INamedTypeSymbol? current = customPolicyType; current is not null; current = current.BaseType)
                    {
                        if (current.GetMembers().Any(m => m is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true }))
                        {
                            return ReportInvalid("the policy's parameterless constructor must initialize its required members");
                        }
                    }
                }

                if (!OnTypeTraversalStarting(customPolicyType))
                {
                    return null;
                }

                OnMemberAccessed(customPolicyType);
                OnMemberAccessed(constructor);
                return new(null, CreateTypeId(customPolicyType));
            }

            if (!Enum.IsDefined(typeof(PropertySkipCondition), condition))
            {
                return ReportInvalid($"'{condition}' is not a valid PropertySkipCondition");
            }

            return condition is PropertySkipCondition.Never ? null : new(condition.ToString(), null);
        }

        PropertySkipPolicyModel? ReportInvalid(string reason)
        {
            ReportDiagnostic(InvalidPropertySkipPolicy, member.Locations.FirstOrDefault(), member.ToDisplayString(), reason);
            return null;
        }
    }
}
