#!/usr/bin/env python3
"""Makes a generated EF Core migration fit the analyzers of this repository.

- The migration class becomes internal (migrations are not public API).
- Each constant array argument (new[] { ... }) becomes a static readonly field (CA1861).
- A multi-row InsertData (object[,]) becomes one InsertData for each row (CA1814).
Run dotnet format afterwards (file-scoped namespace, no byte order mark).
"""
import re
import sys


def fix(path):
    text = open(path, encoding="utf-8-sig").read()
    text = re.sub(r"\bpublic partial class (\w+) : Migration", r"internal partial class \1 : Migration", text)
    text = text.replace("#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional\n\n", "")

    fields = {}

    def array_field(match):
        items = match.group(1).strip()
        names = [n.strip().strip('"') for n in items.split(",")]
        name = "".join(p.capitalize() for n in names for p in n.split("_")) + "Columns"
        fields[name] = items
        return name

    text = re.sub(r"new\[\] \{ ([^}]*) \}", array_field, text)

    def split_rows(match):
        head, rows = match.group(1), match.group(2)
        out = []
        for row in re.findall(r"\{ (.*?) \}(?:,|\s*$)", rows.strip(), flags=re.S):
            out.append(head + "values: new object[] { " + row + " });")
        indent = re.match(r"\s*", head).group(0)
        return ("\n\n").join(out)

    text = re.sub(
        r"(\s*migrationBuilder\.InsertData\((?:(?!values:).)*?)values: new object\[,\]\s*\{(.*?)\n\s*\}\);",
        split_rows,
        text,
        flags=re.S,
    )

    if fields:
        declarations = "".join(
            f"        private static readonly string[] {name} = [{items}];\n" for name, items in sorted(fields.items())
        )
        text = re.sub(r"(internal partial class \w+ : Migration\s*\{\n)", r"\1" + declarations.replace("\\", "\\\\") + "\n", text, count=1)
    open(path, "w", encoding="utf-8").write(text)


for argument in sys.argv[1:]:
    fix(argument)
