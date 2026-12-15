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

        void Add(string key, string kind, int start = 0, string value = null)
        {
            if (fields.Count >= 50000 || fields.ContainsKey(key))
                throw new InvalidDataException("键名重复或配置过于复杂");
            fields.Add(key, new Field { Kind = kind, Start = start, Value = value });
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

        void ReadJson(string path, int depth)
        {
            if (depth > 60) throw new InvalidDataException(Invalid);
            bool obj = Take('{');
            if (obj || Take('['))
            {
                Add(path, obj ? "object" : "array");
                char close = obj ? '}' : ']';
                if (Take(close))
                {
                    if (!obj) fields[path].Kind = "array-0";
                    return;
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
                    ReadJson(Key(path, part), depth + 1);
                } while (Take(','));
                if (!Take(close)) throw new InvalidDataException(Invalid);
                if (!obj) fields[path].Kind = "array-" + index;
                return;
            }
            int start = pos;
            string scalar = Token();
            string kind = scalar == "null" ? "null" : scalar[0] == '"' ? "json-string" : Scalar(scalar, "");
            Add(path, kind, start, scalar);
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
            if (!oldBase.SameStructure(newBase)) throw new InvalidDataException("新旧原版的键、层级或类型有变化");
            var from = new SettingDocument(source, json);
            var to = new SettingDocument(target, json);
            var edits = new List<KeyValuePair<Field, string>>();
            var names = new List<string>();
            int conflicts = 0;
            foreach (var pair in oldBase.fields)
            {
                string key = pair.Key;
                Field a, b;
                if (!from.fields.TryGetValue(key, out a) || !to.fields.TryGetValue(key, out b) ||
                    a.Kind != pair.Value.Kind || b.Kind != pair.Value.Kind)
                    throw new InvalidDataException("实例配置缺少原版键或类型不符");
                if (a.Value == null || Protected.IsMatch(key) ||
                    a.Value == pair.Value.Value || a.Value == b.Value) continue;
                if (b.Value != newBase.fields[key].Value) { conflicts++; continue; }
                edits.Add(new KeyValuePair<Field, string>(b, a.Value));
                if (names.Count < 12) names.Add(key.TrimStart('/').Replace("/", "."));
            }
            note = edits.Count == 0 ? "没有需要迁移的原版设置项" : "合并 " + edits.Count + " 项个人设置";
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
