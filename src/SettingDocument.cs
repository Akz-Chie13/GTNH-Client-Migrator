using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GtnhMigrator
{
    // Keep the target text and the span of every scalar. Only replace those
    // spans, leaving its comments, ordering, line endings, BOM and defaults intact.
    internal sealed class SettingDocument
    {
        sealed class Field
        {
            public string Kind, Value;
            public int Start;
            public Dictionary<string, Field> Children;
        }

        readonly Dictionary<string, Field> fields = new Dictionary<string, Field>(StringComparer.Ordinal);
        readonly string text;
        readonly bool bom;
        const string Invalid = "无法可靠识别配置结构";
        static readonly Regex Protected = new Regex(
            @"(?:^|/)(?:[A-Z]:)?""?_?(?:(?:(?:schema|config|modpack|pack|lastmc|format|file)[._-]?)?version(?:id)?|comment|__type)""?(?:/|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Integer = new Regex(@"^[-+]?[0-9]+$");
        static readonly Regex Number = new Regex(@"^[-+]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][-+]?[0-9]+)?$");
        static readonly Regex Typed = new Regex(@"^([BIDSC]):\s*(.+)$");
        static readonly Regex JsonToken = new Regex(
            @"\G(?:""(?:[^""\\\x00-\x1F]|\\(?:[""\\/bfnrt]|u[0-9a-fA-F]{4}))*""|true|false|null|-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?)");

        public SettingDocument(byte[] data, bool json)
        {
            if (data == null) throw new InvalidDataException("没有对应的原版文件");
            bom = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF;
            int offset = bom ? 3 : 0;
            text = new UTF8Encoding(false, true).GetString(data, offset, data.Length - offset);
            if (text.IndexOf('\0') >= 0) throw new InvalidDataException(Invalid);
            if (json)
            {
                ReadJson("", 0);
                Space();
                if (pos != text.Length) throw new InvalidDataException(Invalid);
            }
            else ReadLines();
            if (fields.Count == 0) throw new InvalidDataException("未识别到设置项");
        }

        static string Key(string parent, string key)
        {
            if (key.Length == 0) throw new InvalidDataException(Invalid);
            return parent + "/" + key.Replace("~", "~0").Replace("/", "~1");
        }

        Field Add(string key, string kind, int start = 0, string value = null)
        {
            if (fields.Count >= 50000 || fields.ContainsKey(key))
                throw new InvalidDataException("键名重复或配置过于复杂");
            var result = new Field { Kind = kind, Start = start, Value = value };
            fields.Add(key, result);
            return result;
        }

        static string Scalar(string value, string type)
        {
            bool boolean = String.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
            if (type != "")
            {
                if (type == "B" && !boolean || type == "I" && !Integer.IsMatch(value) ||
                    type == "D" && !Number.IsMatch(value))
                    throw new InvalidDataException("声明类型与值不匹配");
                return "typed-" + type;
            }
            if (value == "{}" || value == "[]") return "empty-" + value;
            if (value.StartsWith("[", StringComparison.Ordinal) || value.StartsWith("{", StringComparison.Ordinal))
                throw new InvalidDataException("不支持内嵌的复合值");
            return boolean ? "bool" : Integer.IsMatch(value) ? "int" : Number.IsMatch(value) ? "decimal" : "string";
        }

        // Forge configuration files (including typed lists), NEI's nested
        // sections, simple key=value files, and INI sections.
        void ReadLines()
        {
            var stack = new Stack<string>();
            string section = "", pending = null, list = null, listType = "";
            int index = 0;
            foreach (Match line in Regex.Matches(text, @"[^\r\n]+"))
            {
                string trimmed = line.Value.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#") || trimmed.StartsWith(";") ||
                    trimmed.StartsWith("//") || trimmed.StartsWith("!")) continue;
                int start = line.Index + line.Value.Length - line.Value.TrimStart().Length;
                if (list != null)
                {
                    if (trimmed == ">")
                    {
                        fields[list].Kind += "-" + index;
                        list = null;
                        continue;
                    }
                    Add(Key(list, (index++).ToString()), Scalar(trimmed, listType), start, trimmed);
                    continue;
                }
                if (trimmed.StartsWith("~CONFIG_VERSION:", StringComparison.Ordinal) && section == "" && pending == null)
                {
                    Add("/~CONFIG_VERSION", "forge-header");
                    continue;
                }
                if (pending != null)
                {
                    if (trimmed != "{") throw new InvalidDataException(Invalid);
                    trimmed = pending + " {";
                    pending = null;
                }
                if (trimmed == "}")
                {
                    if (stack.Count == 0) throw new InvalidDataException(Invalid);
                    section = stack.Pop();
                    continue;
                }
                if (trimmed.StartsWith("[") && trimmed.EndsWith("]") && stack.Count == 0)
                {
                    section = Key("", trimmed.Substring(1, trimmed.Length - 2).Trim());
                    Add(section, "ini");
                    continue;
                }
                int equals = trimmed.IndexOf('=');
                if (equals < 0 && trimmed.EndsWith("{"))
                {
                    if (stack.Count > 60) throw new InvalidDataException(Invalid);
                    stack.Push(section);
                    section = Key(section, trimmed.Substring(0, trimmed.Length - 1).Trim());
                    Add(section, "section");
                    continue;
                }
                if (equals < 0 && !trimmed.EndsWith("<"))
                {
                    pending = trimmed;
                    continue;
                }
                string name = trimmed.Substring(0, equals >= 0 ? equals : trimmed.Length - 1).Trim();
                Match declared = Typed.Match(name);
                string type = declared.Success ? declared.Groups[1].Value : "";
                string key = Key(section, declared.Success ? declared.Groups[2].Value : name);
                if (equals < 0)
                {
                    if (type == "") throw new InvalidDataException(Invalid);
                    list = key;
                    listType = type;
                    index = 0;
                    Add(list, "list-" + type);
                    continue;
                }
                string right = trimmed.Substring(equals + 1);
                string value = right.TrimStart();
                int position = start + equals + 1 + right.Length - value.Length;
                if (value.EndsWith("\\", StringComparison.Ordinal)) throw new InvalidDataException("不支持跨行转义");
                // Preserve trailing comments on unquoted INI-style values.
                var comment = Regex.Match(value, @"\s+[;#]");
                if (comment.Success)
                {
                    if (value.IndexOfAny(new[] { '"', '\'' }) >= 0) throw new InvalidDataException(Invalid);
                    value = value.Substring(0, comment.Index);
                }
                Add(key, Scalar(value, type), position, value);
            }
            if (pending != null || stack.Count != 0 || list != null) throw new InvalidDataException(Invalid);
        }

        int pos;
        void Space() { while (pos < text.Length && Char.IsWhiteSpace(text[pos])) pos++; }
        bool Take(char c)
        {
            Space();
            if (pos >= text.Length || text[pos] != c) return false;
            pos++;
            return true;
        }

        string Token()
        {
            var match = JsonToken.Match(text, pos);
            if (!match.Success) throw new InvalidDataException(Invalid);
            pos += match.Length;
            return match.Value;
        }

        Field ReadJson(string path, int depth)
        {
            if (depth > 60) throw new InvalidDataException(Invalid);
            bool obj = Take('{');
            if (obj || Take('['))
            {
                Field container = Add(path, obj ? "object" : "array");
                container.Children = new Dictionary<string, Field>(StringComparer.Ordinal);
                char close = obj ? '}' : ']';
                if (Take(close))
                {
                    if (!obj) fields[path].Kind = "array-0";
                    return container;
                }
                int index = 0;
                do
                {
                    Space();
                    string part;
                    if (obj)
                    {
                        string token = Token();
                        if (!token.StartsWith("\"") || token.Contains("\\") || !Take(':'))
                            throw new InvalidDataException(Invalid);
                        part = token.Substring(1, token.Length - 2);
                    }
                    else part = (index++).ToString();
                    container.Children.Add(part, ReadJson(Key(path, part), depth + 1));
                } while (Take(','));
                if (!Take(close)) throw new InvalidDataException(Invalid);
                if (!obj) fields[path].Kind = "array-" + index;
                return container;
            }
            int start = pos;
            string scalar = Token();
            string kind = scalar == "null" ? "null" : scalar[0] == '"' ? "json-string" : Scalar(scalar, "");
            return Add(path, kind, start, scalar);
        }

        const string Changed = "新旧原版的键、层级或类型有变化";
        const string Incompatible = "实例配置缺少原版键或类型不符";

        // Only explicit identifiers are reliable across independently ordered
        // arrays. Do not guess from a display name or a coincidentally unique value.
        static Dictionary<string, Field> ByIdentity(Field array, string id)
        {
            var index = new Dictionary<string, Field>(StringComparer.Ordinal);
            foreach (var item in array.Children.Values)
            {
                Field field;
                if (item.Kind != "object" || !item.Children.TryGetValue(id, out field) ||
                    (field.Kind != "json-string" && field.Kind != "int") || field.Value == "-0" ||
                    field.Value.Contains("\\") || String.IsNullOrWhiteSpace(field.Value.Trim('"')) ||
                    index.ContainsKey(field.Value)) return null;
                index.Add(field.Value, item);
            }
            return index;
        }

        // Ambiguous arrays stay untouched. Still reject the entire file if even
        // the two original versions disagree on the shape of that subtree.
        static bool SameJsonShape(Field a, Field b)
        {
            if (a.Kind != b.Kind) return false;
            if (a.Children == null) return true;
            if (a.Children.Count != b.Children.Count) return false;
            foreach (var child in a.Children)
            {
                Field match;
                if (!b.Children.TryGetValue(child.Key, out match) || !SameJsonShape(child.Value, match)) return false;
            }
            return true;
        }

        static bool SameIdentities(Dictionary<string, Field>[] maps)
        {
            if (maps.Any(m => m == null)) return false;
            return maps.Skip(1).All(m => m.Count == maps[0].Count && maps[0].Keys.All(m.ContainsKey));
        }

        static void MatchJson(string path, Field oldBase, Field newBase, Field from, Field to,
            Action<string, Field, Field, Field, Field> compare, List<string> skipped)
        {
            if (oldBase.Kind != newBase.Kind) throw new InvalidDataException(Changed);
            if (oldBase.Kind != from.Kind || oldBase.Kind != to.Kind) throw new InvalidDataException(Incompatible);
            if (oldBase.Children == null)
            {
                compare(path, oldBase, newBase, from, to);
                return;
            }
            if (oldBase.Children.Count != newBase.Children.Count) throw new InvalidDataException(Changed);
            var versions = new[] { oldBase, newBase, from, to };
            if (oldBase.Kind != "object" && versions.Any(v => v.Children.Values.Any(c => c.Kind == "object")))
            {
                Func<string, bool> has = name => versions.Any(v => v.Children.Values.Any(c =>
                    c.Kind == "object" && c.Children.ContainsKey(name)));
                string id = has("id") ? "id" : "uuid";
                var maps = versions.Select(v => ByIdentity(v, id)).ToArray();
                bool reliable = SameIdentities(maps);
                // If both identifiers exist, they must agree on the very same objects.
                if (reliable && id == "id" && has("uuid"))
                {
                    var uuids = versions.Select(v => ByIdentity(v, "uuid")).ToArray();
                    reliable = SameIdentities(uuids) && maps[0].Keys.All(key =>
                        maps.Skip(1).All(m => m[key].Children["uuid"].Value == maps[0][key].Children["uuid"].Value));
                }
                if (!reliable)
                {
                    if (!SameJsonShape(oldBase, newBase)) throw new InvalidDataException(Changed);
                    // A bad array must not prevent unrelated compatible settings
                    // from merging. Its original target text stays byte-for-byte intact.
                    skipped.Add(path.Length == 0 ? "根数组" : path.TrimStart('/'));
                    return;
                }
                foreach (var key in maps[0].Keys)
                    MatchJson(Key(path, id + "=" + key), maps[0][key], maps[1][key], maps[2][key], maps[3][key], compare, skipped);
                return;
            }
            foreach (var member in oldBase.Children)
            {
                Field updated, a, b;
                if (!newBase.Children.TryGetValue(member.Key, out updated)) throw new InvalidDataException(Changed);
                if (!from.Children.TryGetValue(member.Key, out a) || !to.Children.TryGetValue(member.Key, out b))
                    throw new InvalidDataException(Incompatible);
                MatchJson(Key(path, member.Key), member.Value, updated, a, b, compare, skipped);
            }
        }

        bool SameStructure(SettingDocument other)
        {
            if (fields.Count != other.fields.Count) return false;
            foreach (var pair in fields)
            {
                Field field;
                if (!other.fields.TryGetValue(pair.Key, out field) || field.Kind != pair.Value.Kind) return false;
            }
            return true;
        }

        public static byte[] Merge(byte[] oldDefault, byte[] newDefault, byte[] source, byte[] target,
            bool json, out string note)
        {
            var oldBase = new SettingDocument(oldDefault, json);
            var newBase = new SettingDocument(newDefault, json);
            if (!json && !oldBase.SameStructure(newBase)) throw new InvalidDataException(Changed);
            var from = new SettingDocument(source, json);
            var to = new SettingDocument(target, json);
            var edits = new List<KeyValuePair<Field, string>>();
            var names = new List<string>();
            var skipped = new List<string>();
            int conflicts = 0;
            Action<string, Field, Field, Field, Field> compare = (key, original, updated, a, b) => {
                if (a.Kind != original.Kind || b.Kind != original.Kind) throw new InvalidDataException(Incompatible);
                if (a.Value == null || Protected.IsMatch(key) || a.Value == original.Value || a.Value == b.Value) return;
                if (b.Value != updated.Value) { conflicts++; return; }
                edits.Add(new KeyValuePair<Field, string>(b, a.Value));
                if (names.Count < 12) names.Add(key.TrimStart('/').Replace("/", "."));
            };
            if (json) MatchJson("", oldBase.fields[""], newBase.fields[""], from.fields[""], to.fields[""], compare, skipped);
            else foreach (var pair in oldBase.fields)
            {
                Field a, b;
                if (!from.fields.TryGetValue(pair.Key, out a) || !to.fields.TryGetValue(pair.Key, out b))
                    throw new InvalidDataException(Incompatible);
                compare(pair.Key, pair.Value, newBase.fields[pair.Key], a, b);
            }
            note = edits.Count == 0 ? "没有需要迁移的原版设置项" : "合并 " + edits.Count + " 项个人设置";
            if (skipped.Count > 0)
            {
                string reason = "跳过 " + skipped.Count + " 组对象数组，缺少唯一且一致的 id 或 uuid · " +
                    String.Join("、", skipped.Take(3));
                if (edits.Count == 0) throw new InvalidDataException(reason);
                note += "，" + reason;
            }
            if (conflicts > 0)
            {
                string reason = "保留目标已修改的 " + conflicts + " 项";
                if (edits.Count == 0) throw new InvalidDataException(reason);
                note += "，" + reason;
            }
            if (edits.Count == 0) return null;
            note += " · " + String.Join("、", names) + (edits.Count > names.Count ? "…" : "");
            var result = new StringBuilder(to.text);
            foreach (var edit in edits.OrderByDescending(e => e.Key.Start))
                result.Remove(edit.Key.Start, edit.Key.Value.Length).Insert(edit.Key.Start, edit.Value);
            byte[] output = Encoding.UTF8.GetBytes((to.bom ? "\uFEFF" : "") + result.ToString());
            if (!to.SameStructure(new SettingDocument(output, json)))
                throw new InvalidDataException("合并后结构无法验证");
            return output;
        }
    }
}
