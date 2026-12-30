namespace PolyType;

/// <summary>
/// Specifies when a property value should be skipped by a consuming library.
/// </summary>
#if IS_MAIN_POLYTYPE_PROJECT
public
#else
internal
#endif
enum PropertySkipCondition
{
    /// <summary>
    /// Never skips the property value.
    /// </summary>
    Never = 0,

    /// <summary>
    /// Skips the property value when writing and reading.
    /// </summary>
    Always = 1,

    /// <summary>
    /// Skips the property when writing a value equal to the default value of its type.
    /// </summary>
    WhenWritingDefault = 2,

    /// <summary>
    /// Skips the property when writing a null value.
    /// </summary>
    WhenWritingNull = 3,

    /// <summary>
    /// Skips the property value when writing.
    /// </summary>
    WhenWriting = 4,

    /// <summary>
    /// Skips the property value when reading.
    /// </summary>
    WhenReading = 5,
}
