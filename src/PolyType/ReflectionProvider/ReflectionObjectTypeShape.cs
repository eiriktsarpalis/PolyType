using PolyType.Abstractions;
using PolyType.Utilities;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.Serialization;

namespace PolyType.ReflectionProvider;

[DebuggerTypeProxy(typeof(PolyType.Debugging.ObjectTypeShapeDebugView))]
[RequiresDynamicCode(ReflectionTypeShapeProvider.RequiresDynamicCodeMessage)]
[RequiresUnreferencedCode(ReflectionTypeShapeProvider.RequiresUnreferencedCodeMessage)]
internal abstract class ReflectionObjectTypeShape<T>(ReflectionTypeShapeProvider provider, ReflectionTypeShapeOptions options)
    : ReflectionTypeShape<T>(provider, options), IObjectTypeShape<T>
{
    public sealed override TypeShapeKind Kind => TypeShapeKind.Object;
    public sealed override object? Accept(TypeShapeVisitor visitor, object? state = null) => visitor.VisitObject(this, state);

    public virtual bool IsRecordType => false;
    public virtual bool IsTupleType => false;

    public IReadOnlyList<IPropertyShape> Properties => field ?? CommonHelpers.ExchangeIfNull(ref field, GetProperties().AsReadOnlyList());

    public IConstructorShape? Constructor
    {
        get
        {
            if (!_isConstructorResolved)
            {
                IConstructorShape? constructor = GetConstructor();
                if (constructor is not null)
                {
                    constructor = CommonHelpers.ExchangeIfNull(ref field, constructor);
                }

                Volatile.Write(ref _isConstructorResolved, true);
            }

            return field;
        }
    }

    private bool _isConstructorResolved;

    protected abstract IEnumerable<IPropertyShape> GetProperties();
    protected abstract IConstructorShape? GetConstructor();
}

[RequiresUnreferencedCode(ReflectionTypeShapeProvider.RequiresUnreferencedCodeMessage)]
[RequiresDynamicCode(ReflectionTypeShapeProvider.RequiresDynamicCodeMessage)]
internal sealed class DefaultReflectionObjectTypeShape<T>(ReflectionTypeShapeProvider provider, bool disableMemberResolution, ReflectionTypeShapeOptions options)
    : ReflectionObjectTypeShape<T>(provider, options)
{
    public override bool IsRecordType => _isRecord ??= typeof(T).IsRecordType();
    private bool? _isRecord;

    public override bool IsTupleType => _isTuple ??= typeof(T).IsTupleType();
    private bool? _isTuple;

    public bool IsScalarType => _isScalarType ??= DetermineIsScalarType(typeof(T));
    private bool? _isScalarType;

    protected override IConstructorShape? GetConstructor()
    {
        if (typeof(T).IsAbstract || IsScalarType)
        {
            return null;
        }

        if (IsTupleType)
        {
            IMethodShapeInfo ctorInfo = ReflectionTypeShapeProvider.CreateTupleConstructorShapeInfo(typeof(T));
            return Provider.CreateConstructor(this, ctorInfo);
        }

        PropertyShapeInfo[] allMembers;
        MemberInitializerShapeInfo[] settableMembers;
        NullabilityInfoContext? nullabilityCtx = ReflectionTypeShapeProvider.CreateNullabilityInfoContext();

        List<(ConstructorInfo Ctor, ParameterInfo[] Parameters)> ctorCandidates = GetCandidateConstructors();
        if (ctorCandidates.Count == 0)
        {
            if (typeof(T).IsValueType)
            {
                // If no explicit ctor has been defined, use the implicit default constructor for structs.
                allMembers = [.. GetMembers(nullabilityCtx)];
                settableMembers = GetSettableMembers(allMembers, ctorSetsRequiredMembers: false);
                bool hasRequiredOrInitOnlyMembers = settableMembers.Any(m => m.IsRequired || m.IsInitOnly);
                MethodShapeInfo defaultCtorInfo = CreateDefaultConstructor(hasRequiredOrInitOnlyMembers ? settableMembers : []);
                return Provider.CreateConstructor(this, defaultCtorInfo);
            }

            return null;
        }

        ConstructorInfo? constructorInfo;
        ParameterInfo[] parameters;
        allMembers = [.. GetMembers(nullabilityCtx)];

        if (ctorCandidates.Count == 1)
        {
            (constructorInfo, parameters) = ctorCandidates[0];
        }
        else
        {
            // If the type defines more than one constructors, pick one using the following rules:
            // 1. Minimize the number of required parameters not corresponding to any property/field.
            // 2. Maximize the number of parameters that match read-only properties/fields.
            // 3. Minimize the total number of constructor parameters.

            Dictionary<(Type, string), bool> readableMembers = new(ReflectionTypeShapeProvider.CtorParameterEqualityComparer);
            foreach (var member in allMembers)
            {
                if (member.BaseMemberInfo is PropertyInfo { CanRead: true } or FieldInfo)
                {
                    var key = (member.BaseMemberInfo.GetMemberType(), member.BaseMemberInfo.Name);
                    // For each member, check if it's read-only.
                    // If we've already seen this member (by type and name), keep it marked as read-only
                    // only if ALL occurrences are read-only (e.g., handling shadowing/overrides).
                    bool isCurrentMemberReadOnly = member.BaseMemberInfo switch
                    {
                        PropertyInfo prop => !prop.CanWrite,
                        var field => ((FieldInfo)field).IsInitOnly,
                    };

                    if (readableMembers.TryGetValue(key, out bool isReadOnly))
                    {
                        // If already exists, AND with current member's read-only status
                        readableMembers[key] = isReadOnly && isCurrentMemberReadOnly;
                    }
                    else
                    {
                        // First occurrence, just set to current member's read-only status
                        readableMembers[key] = isCurrentMemberReadOnly;
                    }
                }
            }

            (constructorInfo, parameters) = ctorCandidates
                .OrderByDescending(ctor =>
                {
                    int matchingReadOnlyMemberParamCount = 0;
                    int unmatchedRequiredParamCount = 0;
                    foreach (ParameterInfo param in ctor.Parameters)
                    {
                        if (readableMembers.TryGetValue((param.ParameterType, param.Name!), out bool isReadOnly))
                        {
                            // Do not count settable members as they can be set after any constructor.
                            if (isReadOnly)
                            {
                                matchingReadOnlyMemberParamCount++;
                            }
                        }
                        else if (!param.IsOptional)
                        {
                            unmatchedRequiredParamCount++;
                        }
                    }

                    return (-unmatchedRequiredParamCount, matchingReadOnlyMemberParamCount, -ctor.Parameters.Length);
                })
                .FirstOrDefault();
        }

        var parameterShapeInfos = new MethodParameterShapeInfo[parameters.Length];
        int i = 0;

        foreach (ParameterInfo parameter in parameters)
        {
            Debug.Assert(!parameter.IsOut, "must have been filtered earlier");

            if (string.IsNullOrEmpty(parameter.Name))
            {
                throw new NotSupportedException($"The constructor for type '{parameter.Member.DeclaringType}' has had its parameter names trimmed.");
            }

            Type parameterType = parameter.GetEffectiveParameterType();
            bool isNonNullable = parameter.IsNonNullableAnnotation(nullabilityCtx);
            PropertyShapeInfo? matchingMember = allMembers.FirstOrDefault(member =>
                member.BaseMemberInfo.GetMemberType() == parameterType &&
                CommonHelpers.CamelCaseInvariantComparer.Instance.Equals(parameter.Name, member.BaseMemberInfo.Name));

            ParameterShapeAttribute? parameterShapeAttribute = parameter.GetCustomAttribute<ParameterShapeAttribute>();
            string? logicalName = parameterShapeAttribute?.Name;
            if (logicalName is null && matchingMember is not null)
            {
                // If no custom name is specified, adopt the name from the matching property.
                logicalName = matchingMember.LogicalName ?? matchingMember.BaseMemberInfo.Name;
            }

            // Resolve the parameter's required flag using a "strictest wins" policy across every
            // applicable source. A required assertion always wins: the parameter is required if it
            // is marked required via [ParameterShape(IsRequired = true)] or if the matching property
            // is marked required via [PropertyShape(IsRequired = true)] / [DataMember(IsRequired = true)],
            // even when the parameter declares a default value and even over an opposing
            // [ParameterShape(IsRequired = false)]. Absent any required assertion, an explicit
            // [ParameterShape(IsRequired = false)] relaxes a parameter that would otherwise be
            // required only for lacking a default value, while a property marked not-required never
            // relaxes the parameter (its requiredness is intrinsic to the construction contract).
            bool? isRequired =
                matchingMember?.IsRequiredByAttribute is true || parameterShapeAttribute is { IsRequiredSpecified: true, IsRequired: true } ? true :
                parameterShapeAttribute?.IsRequiredSpecified is true ? false :
                null;

            parameterShapeInfos[i++] = new(parameter, isNonNullable, matchingMember?.BaseMemberInfo, logicalName, isRequired, matchingMember?.SkipPolicy);
        }

        bool setsRequiredMembers = constructorInfo.SetsRequiredMembers();
        settableMembers = GetSettableMembers(allMembers, setsRequiredMembers);
        List<MemberInitializerShapeInfo>? memberInitializers = null;

        if (parameters.Length > 0 || settableMembers.Any(m => m.IsRequired || m.IsInitOnly))
        {
            // Constructors with parameters, or constructors with required or init-only members
            // are deemed to be parameterized, in which case we also include *all* settable
            // members in the shape signature.
            foreach (MemberInitializerShapeInfo memberInitializer in settableMembers)
            {
                if (!memberInitializer.IsRequiredBySyntax && parameterShapeInfos.Any(p => p.MatchingMember == memberInitializer.MemberInfo))
                {
                    // Deduplicate any properties whose signature matches a constructor parameter.
                    // Members declared with the 'required' keyword are exempt since they must be set
                    // using an object initializer; their required-ness can't be satisfied by the parameter alone.
                    continue;
                }

                (memberInitializers ??= []).Add(memberInitializer);
            }
        }

        var ctorShapeInfo = new MethodShapeInfo(typeof(T), constructorInfo, parameterShapeInfos, memberInitializers?.ToArray());
        return Provider.CreateConstructor(this, ctorShapeInfo);

        static MethodShapeInfo CreateDefaultConstructor(MemberInitializerShapeInfo[]? memberInitializers)
            => new(typeof(T), method: null, parameters: [], memberInitializers: memberInitializers);

        static MemberInitializerShapeInfo[] GetSettableMembers(PropertyShapeInfo[] allMembers, bool ctorSetsRequiredMembers)
        {
            return allMembers
                .Where(m => m.BaseMemberInfo is PropertyInfo { CanWrite: true } or FieldInfo { IsInitOnly: false })
                .Select(m => new MemberInitializerShapeInfo(m.BaseMemberInfo, m.LogicalName, ctorSetsRequiredMembers, m.IsSetterNonNullable, m.IsRequiredByAttribute, m.SkipPolicy))
                .OrderByDescending(m => m.IsRequired || m.IsInitOnly) // Shift required or init members first
                .ToArray();
        }

        List<(ConstructorInfo, ParameterInfo[])> GetCandidateConstructors()
        {
            List<(ConstructorInfo, ParameterInfo[])> results = [];
            bool foundCtorWithShapeAttribute = false;
            foreach (ConstructorInfo constructorInfo in typeof(T).GetConstructors(AllInstanceMembers))
            {
                bool hasShapeAttribute = constructorInfo.GetCustomAttribute<ConstructorShapeAttribute>() != null;
                if (hasShapeAttribute)
                {
                    if (foundCtorWithShapeAttribute)
                    {
                        throw new InvalidOperationException(
                            $"The type '{typeof(T)}' has duplicate {nameof(ConstructorShapeAttribute)} annotations.");
                    }

                    foundCtorWithShapeAttribute = true;
                    results.Clear(); // Clear out any unannotated ctors we've already added.
                }
                else if (foundCtorWithShapeAttribute)
                {
                    // Skip unannotated constructors if we've already found one with the attribute.
                    continue;
                }
                else if (!constructorInfo.IsPublic)
                {
                    // Skip unannotated constructors that aren't public.
                    continue;
                }

                ParameterInfo[] parameters = constructorInfo.GetParameters();
                if (parameters.Any(param => param.IsOut || !param.GetEffectiveParameterType().CanBeGenericArgument()))
                {
                    // Skip constructors with unsupported parameter types or out parameters
                    continue;
                }

                if (IsRecordType && parameters is [ParameterInfo singleParam] &&
                    singleParam.ParameterType == typeof(T))
                {
                    // Skip the copy constructor in record types
                    continue;
                }

                results.Add((constructorInfo, parameters));
            }

            return results;
        }
    }

    protected override IEnumerable<IPropertyShape> GetProperties()
    {
        if (IsScalarType)
        {
            yield break;
        }

        if (IsTupleType)
        {
            int i = 0;
            foreach (var field in ReflectionHelpers.EnumerateTupleMemberPaths(typeof(T)))
            {
                PropertyShapeInfo propertyShapeInfo = new(typeof(T), field.Member, DerivedMemberInfo: field.Member, field.ParentMembers, field.LogicalName);
                yield return Provider.CreateProperty(this, propertyShapeInfo, position: i++);
            }

            yield break;
        }

        int p = 0;
        NullabilityInfoContext? nullabilityCtx = ReflectionTypeShapeProvider.CreateNullabilityInfoContext();
        foreach (PropertyShapeInfo member in GetMembers(nullabilityCtx))
        {
            yield return Provider.CreateProperty(this, member, position: p++);
        }
    }

    private IEnumerable<PropertyShapeInfo> GetMembers(NullabilityInfoContext? nullabilityCtx)
    {
        Debug.Assert(!IsScalarType);
        List<PropertyShapeInfo> results = [];
        HashSet<string>? propertyNames = null;
        bool isOrderSpecified = false;

        foreach (MemberInfo memberInfo in typeof(T).ResolveVisibleMembers())
        {
            if (memberInfo is PropertyInfo propertyInfo &&
                !propertyInfo.IsStatic() &&
                propertyInfo.GetIndexParameters().Length == 0 &&
                propertyInfo.PropertyType.CanBeGenericArgument() &&
                !propertyInfo.IsExplicitInterfaceImplementation())
            {
                HandleMember(propertyInfo, nullabilityCtx);
            }

            if (memberInfo is FieldInfo { IsStatic: false } fieldInfo &&
                fieldInfo.FieldType.CanBeGenericArgument())
            {
                HandleMember(fieldInfo, nullabilityCtx);
            }
        }

        return isOrderSpecified ? results.OrderBy(r => r.Order) : results;

        void HandleMember(MemberInfo memberInfo, NullabilityInfoContext? nullabilityCtx)
        {
            // Use the most derived member for attribute resolution but
            // use the base definition to determine the member signatures
            // (overrides might declare partial signatures, e.g. only overriding the getter or setter).
            MemberInfo derivedMemberInfo = memberInfo;
            memberInfo = memberInfo is PropertyInfo p ? p.GetBaseDefinition() : memberInfo;

            string? logicalName = null;
            bool includeNonPublic = false;
            int order = 0;
            bool? isRequiredByAttribute = null;
            PropertySkipPolicyInfo? skipPolicy = null;

            if (derivedMemberInfo.GetCustomAttribute<PropertyShapeAttribute>(inherit: true) is { } propertyShapeAttr)
            {
                // If the attribute is present, use the value of the Ignore property to determine its inclusion.
                if (propertyShapeAttr.Ignore)
                {
                    return;
                }

                logicalName = propertyShapeAttr.Name;
                if (propertyShapeAttr.Order != 0)
                {
                    order = propertyShapeAttr.Order;
                    isOrderSpecified = true;
                }

                includeNonPublic = true;
                if (propertyShapeAttr.IsRequiredSpecified)
                {
                    isRequiredByAttribute = propertyShapeAttr.IsRequired;
                }

                skipPolicy = PropertySkipPolicyInfo.Resolve(derivedMemberInfo, propertyShapeAttr);
            }
            else if (memberInfo.DeclaringType!.IsDefined(typeof(DataContractAttribute), inherit: false))
            {
                if (derivedMemberInfo.GetCustomAttribute<DataMemberAttribute>() is not { } dataMemberAttr)
                {
                    // Always skip members not explicitly annotated with DataMemberAttribute.
                    return;
                }

                logicalName = dataMemberAttr.Name;
                if (dataMemberAttr.Order != -1)
                {
                    order = dataMemberAttr.Order;
                    isOrderSpecified = true;
                }

                includeNonPublic = true;
                if (dataMemberAttr.IsRequired)
                {
                    isRequiredByAttribute = true;
                }

                if (!dataMemberAttr.EmitDefaultValue)
                {
                    skipPolicy = new(PropertySkipCondition.WhenWritingDefault);
                }
            }
            else if (derivedMemberInfo.GetCustomAttribute<IgnoreDataMemberAttribute>() is not null)
            {
                // If not a data contract and no property shape attribute is present,
                // ignore members annotated with IgnoreDataMemberAttribute.
                return;
            }
            else
            {
                // If no attribute is present, only include members that have at least one public accessor.
                memberInfo.ResolveAccessibility(out bool isGetterPublic, out bool isSetterPublic);
                if (!isGetterPublic && !isSetterPublic)
                {
                    return;
                }
            }

            string name = logicalName ?? memberInfo.Name;
            if (!(propertyNames ??= new()).Add(name))
            {
                throw new NotSupportedException(
                    $"Conflicting members named '{name}' were found on type '{Type}'. " +
                     "Consider renaming one of them or disambiguating via the PropertyShapeAttribute.Name property.");
            }

            memberInfo.ResolveNullableAnnotation(nullabilityCtx, out bool isGetterNonNullable, out bool isSetterNonNullable);
            results.Add(new(
                typeof(T),
                memberInfo,
                derivedMemberInfo,
                LogicalName: logicalName,
                Order: order,
                IncludeNonPublicAccessors: includeNonPublic,
                IsGetterNonNullable: isGetterNonNullable,
                IsSetterNonNullable: isSetterNonNullable,
                IsRequiredByAttribute: isRequiredByAttribute,
                SkipPolicy: skipPolicy));
        }
    }

    private const BindingFlags AllInstanceMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private bool DetermineIsScalarType(Type type)
    {
        // A primitive or self-contained value type that
        // shouldn't expose its properties or constructors.
        return disableMemberResolution ||
            type.IsPrimitive ||
            type == typeof(object) ||
            type == typeof(string) ||
            type == typeof(decimal) ||
            type == typeof(DateTime) ||
            type == typeof(DateTimeOffset) ||
            type == typeof(TimeSpan) ||
            type == typeof(Guid) ||
            type == typeof(Version) ||
            type == typeof(Uri) ||
            type == typeof(System.Numerics.BigInteger) ||
            type.FullName is "System.UInt128" or "System.Int128" or "System.Half" or
                "System.DateOnly" or "System.TimeOnly" or "System.Text.Rune" ||
            type == typeof(System.Threading.CancellationToken) ||
            typeof(MemberInfo).IsAssignableFrom(type) ||
            typeof(Delegate).IsAssignableFrom(type) ||
            typeof(Exception).IsAssignableFrom(type) ||
            typeof(Task).IsAssignableFrom(type) ||
            type == typeof(System.Threading.Tasks.ValueTask) ||
            (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(System.Threading.Tasks.ValueTask<>));
    }
}