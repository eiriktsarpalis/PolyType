namespace PolyType;

/// <summary>
/// Configures the shape of a property or field for a given type.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
public sealed class PropertyShapeAttribute : Attribute
{
    private bool? _isRequired;
    private PropertySkipCondition? _skipCondition;
    private bool _isSkipPolicySpecified;

    /// <summary>
    /// Gets a custom name to be used for the particular property or field.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Gets the order in which the property or field should be included in the shape model.
    /// </summary>
    public int Order { get; init; }

    /// <summary>
    /// Gets a value indicating whether the annotated property or field should be ignored in the shape model.
    /// </summary>
    public bool Ignore { get; init; }

    /// <summary>
    /// Gets the condition under which a consuming library should skip the property value.
    /// </summary>
    /// <remarks>
    /// Cannot be specified together with <see cref="SkipPolicy"/>.
    /// Defaults to <see cref="PropertySkipCondition.Never"/>. Data-member skip settings are not
    /// consulted when this attribute is present.
    /// Unlike <see cref="Ignore"/>, this setting does not remove the property from the shape model.
    /// </remarks>
    public PropertySkipCondition SkipCondition
    {
        get => _skipCondition ?? PropertySkipCondition.Never;
        init => _skipCondition = value;
    }

    /// <summary>
    /// Gets the type implementing a custom <see cref="IPropertySkipPolicy{TProperty}"/> for the property.
    /// </summary>
    /// <remarks>
    /// The type must implement the policy for the property's exact type. Open generic types are closed
    /// by inferring their type arguments from that implementation and the property type. All type arguments
    /// must be inferred unambiguously and satisfy their declared constraints.
    /// The resolved type must be concrete and have a public parameterless constructor.
    /// Value types can use their implicit default constructor.
    /// Cannot be specified together with <see cref="SkipCondition"/>.
    /// </remarks>
    public Type? SkipPolicy
    {
        get;
        init
        {
            field = value;
            _isSkipPolicySpecified = true;
        }
    }

    /// <summary>
    /// Gets a value indicating whether an argument should be supplied from the data source
    /// rather than relying on the default value of the parameter or its type.
    /// </summary>
    public bool IsRequired
    {
        get => _isRequired ?? false;
        set => _isRequired = value;
    }

    /// <summary>
    /// Gets a value indicating whether <see cref="IsRequired"/> was explicitly set.
    /// </summary>
    internal bool IsRequiredSpecified => _isRequired.HasValue;

    internal bool IsSkipConditionSpecified => _skipCondition.HasValue;
    internal bool IsSkipPolicySpecified => _isSkipPolicySpecified;
}
