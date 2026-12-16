namespace Astra.Build;

// Offline Draft 2020-12 vocabulary used by docs/schemas. Reject unimplemented
// assertion keywords, so a future contract cannot silently bypass this check.
internal static class Schema
{
    private static readonly string[] Types = ["array", "object", "integer", "number", "boolean", "null", "string"];
    private static Value Reference(Value root, Value path)
    {
        Require(path.StartsWith("#/"), $"Unsupported schema reference {path}");
        foreach (string part in path.ToString()[2..].Split('/'))
            root = root[part.Replace("~1", "/").Replace("~0", "~")];
        return root;
    }
    public static void Check(Value root)
    {
        Require(root["$schema"] == "https://json-schema.org/draft/2020-12/schema", "Unexpected schema dialect");
        void Visit(Value schema)
        {
            if (schema.Data is bool) return;
            Require(schema.IsMap, "Invalid schema node");
            foreach (var (keyword, v) in schema.Fields)
            {
                switch (keyword.ToString())
                {
                    case "default": case "const": break;
                    case "title": case "description": case "$schema": case "format": Require(v.IsText, keyword); break;
                    case "$ref": Reference(root, v); break;
                    case "pattern": Require(v.IsText, keyword); _ = new Regex(v.ToString()); break;
                    case "$defs":
                    case "properties":
                        Require(v.IsMap, keyword);
                        foreach (var child in v.Values()) Visit(child);
                        break;
                    case "additionalProperties": case "items": case "propertyNames": Visit(v); break;
                    case "anyOf": Require(v.IsList && v.Length > 0, keyword); foreach (var x in v) Visit(x); break;
                    case "enum": Require(v.IsList && v.Length > 0 && Distinct(v).Length == v.Length, keyword); break;
                    case "minItems": Require(v.IsInteger && v >= 0, keyword); break;
                    case "uniqueItems": Require(v.Data is bool, keyword); break;
                    case "required": Require(v.IsList && v.All(k => k.IsText) && Distinct(v).Length == v.Length, keyword); break;
                    case "type":
                        var names = v.IsList ? v : Seq(v);
                        Require(names.Length > 0 && names.All(t => Types.Contains(t.ToString())) && names.Length == Distinct(names).Length, "Invalid schema types");
                        break;
                    default: throw Failure($"Unsupported schema keyword {keyword}");
                }
            }
        }
        Visit(root);
    }
    public static void Validate(Value root, Value document) => Require(IsValid(root, document), $"Schema validation failed for {root.Get("title")}");
    public static bool IsValid(Value root, Value document)
    {
        bool Valid(Value schema, Value instance)
        {
            if (schema.Data is bool allow) return allow;
            if (schema.Has("$ref") && !Valid(Reference(root, schema["$ref"]), instance)) return false;
            if (schema.Has("const") && schema["const"] != instance) return false;
            if (schema.Has("enum") && !schema["enum"].Has(instance)) return false;
            if (schema.Has("anyOf") && !schema["anyOf"].Any(sub => Valid(sub, instance))) return false;
            if (schema.Has("type"))
            {
                var types = schema["type"];
                if (!types.IsList) types = Seq(types);
                bool match = instance.Data switch
                {
                    null => types.Has("null"),
                    bool => types.Has("boolean"),
                    string => types.Has("string"),
                    long => types.Has("integer") || types.Has("number"),
                    double n => types.Has("number") || types.Has("integer") && double.IsInteger(n),
                    _ => types.Has(instance.IsMap ? "object" : "array")
                };
                if (!match) return false;
            }
            if (instance.IsText && schema.Has("pattern") &&
                !Regex.IsMatch(instance.ToString(), schema["pattern"].ToString(), RegexOptions.None, TimeSpan.FromSeconds(2))) return false;
            if (instance.IsList)
            {
                if (instance.Length < schema.Get("minItems", 0)) return false;
                if (schema.Get("uniqueItems").HasValue && Distinct(instance).Length != instance.Length) return false;
                if (schema.Has("items") && !instance.All(x => Valid(schema["items"], x))) return false;
            }
            if (instance.IsMap)
            {
                if (schema.Has("required") && !schema["required"].All(instance.Has)) return false;
                var properties = schema.Get("properties", Map());
                foreach (var (name, content) in instance.Fields)
                {
                    if (schema.Has("propertyNames") && !Valid(schema["propertyNames"], name)) return false;
                    if (!Valid(properties.Get(name, schema.Get("additionalProperties", true)), content)) return false;
                }
            }
            return true;
        }
        return Valid(root, document);
    }
}
