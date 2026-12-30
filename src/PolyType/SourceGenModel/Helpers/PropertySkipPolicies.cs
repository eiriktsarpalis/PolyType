using System.ComponentModel;

namespace PolyType.SourceGenModel;

/// <summary>
/// Skips property values when writing and reading.
/// </summary>
/// <typeparam name="TProperty">The type of the property value.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class AlwaysPropertySkipPolicy<TProperty> : IPropertySkipPolicy<TProperty>
{
    /// <summary>
    /// Gets the singleton policy instance.
    /// </summary>
    public static AlwaysPropertySkipPolicy<TProperty> Instance { get; } = new();

    private AlwaysPropertySkipPolicy() { }

    /// <inheritdoc/>
    public bool ShouldSkipOnWrite(in TProperty? value) => true;

    /// <inheritdoc/>
    public bool ShouldSkipOnRead(in TProperty? value) => true;
}

/// <summary>
/// Skips property values equal to the default value of their type when writing.
/// </summary>
/// <typeparam name="TProperty">The type of the property value.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class WhenWritingDefaultPropertySkipPolicy<TProperty> : IPropertySkipPolicy<TProperty>
{
    /// <summary>
    /// Gets the singleton policy instance.
    /// </summary>
    public static WhenWritingDefaultPropertySkipPolicy<TProperty> Instance { get; } = new();

    private WhenWritingDefaultPropertySkipPolicy() { }

    /// <inheritdoc/>
    public bool ShouldSkipOnWrite(in TProperty? value) => EqualityComparer<TProperty>.Default.Equals(value!, default!);

    /// <inheritdoc/>
    public bool ShouldSkipOnRead(in TProperty? value) => false;
}

/// <summary>
/// Skips null property values when writing.
/// </summary>
/// <typeparam name="TProperty">The type of the property value.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class WhenWritingNullPropertySkipPolicy<TProperty> : IPropertySkipPolicy<TProperty>
{
    /// <summary>
    /// Gets the singleton policy instance.
    /// </summary>
    public static WhenWritingNullPropertySkipPolicy<TProperty> Instance { get; } = new();

    private WhenWritingNullPropertySkipPolicy() { }

    /// <inheritdoc/>
    public bool ShouldSkipOnWrite(in TProperty? value) => value is null;

    /// <inheritdoc/>
    public bool ShouldSkipOnRead(in TProperty? value) => false;
}

/// <summary>
/// Skips property values when writing.
/// </summary>
/// <typeparam name="TProperty">The type of the property value.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class WhenWritingPropertySkipPolicy<TProperty> : IPropertySkipPolicy<TProperty>
{
    /// <summary>
    /// Gets the singleton policy instance.
    /// </summary>
    public static WhenWritingPropertySkipPolicy<TProperty> Instance { get; } = new();

    private WhenWritingPropertySkipPolicy() { }

    /// <inheritdoc/>
    public bool ShouldSkipOnWrite(in TProperty? value) => true;

    /// <inheritdoc/>
    public bool ShouldSkipOnRead(in TProperty? value) => false;
}

/// <summary>
/// Skips property values when reading.
/// </summary>
/// <typeparam name="TProperty">The type of the property value.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class WhenReadingPropertySkipPolicy<TProperty> : IPropertySkipPolicy<TProperty>
{
    /// <summary>
    /// Gets the singleton policy instance.
    /// </summary>
    public static WhenReadingPropertySkipPolicy<TProperty> Instance { get; } = new();

    private WhenReadingPropertySkipPolicy() { }

    /// <inheritdoc/>
    public bool ShouldSkipOnWrite(in TProperty? value) => false;

    /// <inheritdoc/>
    public bool ShouldSkipOnRead(in TProperty? value) => true;
}
