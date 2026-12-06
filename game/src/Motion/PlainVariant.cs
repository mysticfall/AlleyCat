using Godot;
using Godot.Collections;

namespace AlleyCat.Motion;

/// <summary>Converts imported metadata Variants into plain .NET object graphs for Godot-independent parsing.</summary>
internal static class PlainVariant
{
    /// <summary>
    /// Converts dictionaries to <see cref="IReadOnlyDictionary{TKey,TValue}" /> keyed by text, arrays and packed
    /// arrays to <see cref="IReadOnlyList{T}" />, and scalars to <see cref="string" />, <see cref="long" />,
    /// <see cref="double" /> or <see cref="bool" />.
    /// </summary>
    public static object? From(Variant value) => value.VariantType switch
    {
        Variant.Type.Nil => null,
        Variant.Type.Bool => value.AsBool(),
        Variant.Type.Int => value.AsInt64(),
        Variant.Type.Float => value.AsDouble(),
        Variant.Type.String or Variant.Type.StringName => value.AsString(),
        Variant.Type.Dictionary => FromDictionary(value.AsGodotDictionary()),
        Variant.Type.Array => value.AsGodotArray().Select(From).ToList().AsReadOnly(),
        Variant.Type.PackedStringArray => value.AsStringArray().Cast<object?>().ToList().AsReadOnly(),
        Variant.Type.PackedInt32Array => value.AsInt32Array().Select(item => (object?)(long)item).ToList().AsReadOnly(),
        Variant.Type.PackedInt64Array => value.AsInt64Array().Select(item => (object?)item).ToList().AsReadOnly(),
        Variant.Type.PackedFloat32Array => value.AsFloat32Array().Select(item => (object?)(double)item).ToList().AsReadOnly(),
        Variant.Type.PackedFloat64Array => value.AsFloat64Array().Select(item => (object?)item).ToList().AsReadOnly(),
        Variant.Type.Vector2 => throw new NotImplementedException(),
        Variant.Type.Vector2I => throw new NotImplementedException(),
        Variant.Type.Rect2 => throw new NotImplementedException(),
        Variant.Type.Rect2I => throw new NotImplementedException(),
        Variant.Type.Vector3 => throw new NotImplementedException(),
        Variant.Type.Vector3I => throw new NotImplementedException(),
        Variant.Type.Transform2D => throw new NotImplementedException(),
        Variant.Type.Vector4 => throw new NotImplementedException(),
        Variant.Type.Vector4I => throw new NotImplementedException(),
        Variant.Type.Plane => throw new NotImplementedException(),
        Variant.Type.Quaternion => throw new NotImplementedException(),
        Variant.Type.Aabb => throw new NotImplementedException(),
        Variant.Type.Basis => throw new NotImplementedException(),
        Variant.Type.Transform3D => throw new NotImplementedException(),
        Variant.Type.Projection => throw new NotImplementedException(),
        Variant.Type.Color => throw new NotImplementedException(),
        Variant.Type.NodePath => throw new NotImplementedException(),
        Variant.Type.Rid => throw new NotImplementedException(),
        Variant.Type.Object => throw new NotImplementedException(),
        Variant.Type.Callable => throw new NotImplementedException(),
        Variant.Type.Signal => throw new NotImplementedException(),
        Variant.Type.PackedByteArray => throw new NotImplementedException(),
        Variant.Type.PackedVector2Array => throw new NotImplementedException(),
        Variant.Type.PackedVector3Array => throw new NotImplementedException(),
        Variant.Type.PackedColorArray => throw new NotImplementedException(),
        Variant.Type.PackedVector4Array => throw new NotImplementedException(),
        Variant.Type.Max => throw new NotImplementedException(),
        _ => throw new InvalidDataException($"Unsupported metadata value of type {value.VariantType}.")
    };

    private static IReadOnlyDictionary<string, object?> FromDictionary(Dictionary dictionary)
    {
        System.Collections.Generic.Dictionary<string, object?> result = new(StringComparer.Ordinal);
        foreach (KeyValuePair<Variant, Variant> pair in dictionary)
        {
            if (pair.Key.VariantType is not (Variant.Type.String or Variant.Type.StringName))
            {
                throw new InvalidDataException($"Unsupported metadata key of type {pair.Key.VariantType}.");
            }

            result[pair.Key.AsString()] = From(pair.Value);
        }

        return result.AsReadOnly();
    }
}
