namespace PolyType;

/// <summary>
/// Determines whether a property value should be skipped when writing or reading.
/// </summary>
/// <typeparam name="TProperty">The type of the property value.</typeparam>
/// <remarks>
/// Implementations are cached by property and parameter shapes and must support concurrent calls.
/// A read check inspects the incoming value after decoding and before validation or assignment.
/// A skipped incoming value is treated as absent, including for required-value validation.
/// </remarks>
public interface IPropertySkipPolicy<TProperty>
{
    /// <summary>
    /// Determines whether the property value should be omitted when writing.
    /// </summary>
    /// <param name="value">The value obtained from the property.</param>
    /// <returns>Whether the value should be skipped.</returns>
    bool ShouldSkipOnWrite(in TProperty? value);

    /// <summary>
    /// Determines whether an incoming property value should be discarded when reading.
    /// </summary>
    /// <param name="value">The decoded incoming value.</param>
    /// <returns>Whether the value should be skipped without assignment.</returns>
    bool ShouldSkipOnRead(in TProperty? value);
}
