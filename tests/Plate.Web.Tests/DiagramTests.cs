using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Web.Data;

namespace Plate.Web.Tests;

/// <summary>
/// The database and class diagrams in diploma/diagrams show what is in the code: a column, type, key or relation that
/// is drawn wrong, or left out after a change, fails here. The use cases, the architecture and the sequences have
/// nothing to be compared with and are read by hand.
/// </summary>
public partial class DiagramTests
{
    /// <summary>Identity's tables that this app never writes to; the diagrams' README says they are not drawn.</summary>
    private static readonly string[] NotDrawn = ["AspNetRoleClaims", "AspNetUserClaims", "AspNetUserLogins", "AspNetUserTokens"];

    private static readonly string Folder = Path.Combine(RepoPaths.Root, "diploma", "diagrams");

    [Fact]
    public void The_full_database_diagrams_show_every_table_column_and_relation()
    {
        var tables = Tables();
        List<string> inFull = [], drawn = [];
        foreach (var file in Files("05"))
        {
            var diagram = Read(file, DatabaseLink());
            var full = diagram.Boxes.Where(b => b.Value.Length == tables[b.Key].Columns.Count()).Select(b => b.Key).ToList();
            foreach (var (table, rows) in diagram.Boxes)
            {
                rows.Should().BeSubsetOf(tables[table].Columns.Select(c => Row(tables[table], c)), "{0} shows columns of {1}", file, table);
            }

            // A table drawn with only its key and name is there for others to point at: its own relations may be missing.
            var links = diagram.Links.Select(DatabaseLinkText).ToList();
            var possible = Relations(tables, diagram.Boxes.Keys, diagram.Boxes.Keys);
            links.Should().BeSubsetOf(possible, "{0} draws only foreign keys", file).And.OnlyHaveUniqueItems();
            links.Should().Contain(Relations(tables, full, diagram.Boxes.Keys), "{0} draws the foreign keys of its tables", file);
            inFull.AddRange(full);
            drawn.AddRange(links);
        }

        var all = tables.Keys.Except(NotDrawn).ToList();
        inFull.Should().BeEquivalentTo(all, "each table is described once");
        drawn.Distinct().Should().BeEquivalentTo(Relations(tables, all, all));
    }

    [Fact]
    public void The_overview_of_the_database_shows_every_relation_between_its_tables()
    {
        var diagram = Read(Files("04").Single(), DatabaseLink());

        diagram.Links.Select(DatabaseLinkText).Should().BeEquivalentTo(Relations(Tables(), diagram.Boxes.Keys, diagram.Boxes.Keys));
    }

    [Fact]
    public void The_class_diagrams_show_the_classes_as_they_are()
    {
        foreach (var file in Files("03"))
        {
            var diagram = Read(file, ClassLink());
            foreach (var (name, lines) in diagram.Boxes)
            {
                var type = CoreType(name);
                lines.Where(l => l.StartsWith("<<", StringComparison.Ordinal)).Should().Equal(Kind(type), "{0} says what {1} is", file, name);
                var members = lines.Where(l => !l.StartsWith("<<", StringComparison.Ordinal));
                if (type.IsEnum)
                {
                    members.Should().Equal(Enum.GetNames(type), "{0} lists the values of {1}", file, name);
                }
                else
                {
                    members.Should().BeSubsetOf(Members(type), "{0} shows members of {1}", file, name);
                }
            }

            foreach (var link in diagram.Links)
            {
                CheckClassLink(file, link);
            }
        }
    }

    [Fact]
    public void The_documents_name_every_diagram_and_only_existing_ones()
    {
        var named = Directory.GetFiles(Path.Combine(RepoPaths.Root, "diploma"), "*.md", SearchOption.AllDirectories)
            .SelectMany(f => DiagramName().Matches(File.ReadAllText(f))).Select(m => m.Value).Distinct();

        named.Should().BeEquivalentTo(Files("").Select(Path.GetFileName));
    }

    private static string[] Files(string prefix)
    {
        var files = Directory.GetFiles(Folder, prefix + "*.mmd").Order().ToArray();
        files.Should().NotBeEmpty();
        return files;
    }

    private sealed record Diagram(Dictionary<string, string[]> Boxes, List<GroupCollection> Links);

    /// <summary>The boxes with the lines inside them, and the relations. An unknown line fails, so nothing goes unchecked.</summary>
    private static Diagram Read(string file, Regex link)
    {
        var diagram = new Diagram([], []);
        string? name = null;
        List<string> inside = [];
        foreach (var line in File.ReadAllLines(file))
        {
            if (name is not null && line == "    }")
            {
                diagram.Boxes.Add(name, [.. inside]);
                name = null;
                inside.Clear();
            }
            else if (name is not null)
            {
                inside.Add(line.Trim());
            }
            else if (Box().Match(line) is { Success: true } box)
            {
                if (box.Groups["open"].Success)
                {
                    name = box.Groups["name"].Value;
                }
                else
                {
                    diagram.Boxes.Add(box.Groups["name"].Value, []);
                }
            }
            else if (link.Match(line) is { Success: true } found)
            {
                diagram.Links.Add(found.Groups);
            }
            else
            {
                line.Should().MatchRegex(@"^(%%.*|erDiagram|classDiagram|    direction (TB|LR))?$", "every line of {0} is understood", file);
            }
        }

        return diagram;
    }

    private static Dictionary<string, ITable> Tables()
    {
        using var identity = new ServiceCollection()
            .Configure<IdentityOptions>(o => o.Stores.SchemaVersion = IdentitySchemaVersions.Version3).BuildServiceProvider();
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused")
            .UseApplicationServiceProvider(identity).Options, new FixedCurrentUser(null));
        return db.Model.GetRelationalModel().Tables.ToDictionary(t => t.Name);
    }

    /// <summary>A column as the diagrams write it: "text UserId PK,FK". UK is a unique value on its own, with no condition.</summary>
    private static string Row(ITable table, IColumn column)
    {
        string[] keys =
        [
            .. table.PrimaryKey!.Columns.Contains(column) ? ["PK"] : (string[])[],
            .. table.ForeignKeyConstraints.Any(k => k.Columns.Contains(column)) ? ["FK"] : (string[])[],
            .. table.Indexes.Any(i => i.IsUnique && i.Filter is null && i.Columns is [var only] && only == column) ? ["UK"] : (string[])[],
        ];
        var type = Size().Replace(column.StoreType, "").Replace("character varying", "varchar")
            .Replace("timestamp with time zone", "timestamptz").Replace("integer", "int").Replace("boolean", "bool");
        return $"{type} {column.Name} {string.Join(',', keys)}".TrimEnd();
    }

    /// <summary>The foreign keys from some tables to others, as "FoodItems 0..1, FoodLog 0..*": how many rows are at each end.</summary>
    private static List<string> Relations(Dictionary<string, ITable> tables, ICollection<string> from, ICollection<string> to) =>
    [
        .. from table in @from.Select(name => tables[name])
           from key in table.ForeignKeyConstraints
           where to.Contains(key.PrincipalTable.Name)
           let once = table.PrimaryKey!.Columns.ToHashSet().SetEquals(key.Columns)
               || table.Indexes.Any(i => i.IsUnique && i.Filter is null && i.Columns.ToHashSet().SetEquals(key.Columns))
           select RelationText(key.PrincipalTable.Name, key.Columns.Any(c => c.IsNullable) ? "0..1" : "1", table.Name, once ? "0..1" : "0..*"),
    ];

    private static string DatabaseLinkText(GroupCollection link) =>
        RelationText(link["left"].Value, HowMany(link["leftEnd"].Value), link["right"].Value, HowMany(link["rightEnd"].Value));

    private static string RelationText(string one, string ones, string other, string others) =>
        string.Join(", ", new[] { $"{one} {ones}", $"{other} {others}" }.Order(StringComparer.Ordinal));

    private static string HowMany(string end) => end switch
    {
        "||" => "1",
        "|o" or "o|" => "0..1",
        "}o" or "o{" => "0..*",
        _ => throw new ArgumentOutOfRangeException(nameof(end), end, "Not used in these diagrams."),
    };

    private static Type CoreType(string name) => typeof(UserProfile).Assembly.GetTypes().Single(t => t.Name == name);

    private static string[] Kind(Type type) =>
        type.IsEnum ? ["<<enumeration>>"]
        : type.IsInterface ? ["<<interface>>"]
        : type is { IsAbstract: true, IsSealed: true } ? ["<<static>>"]
        : type is { IsAbstract: true } ? ["<<abstract>>"]
        : type.GetMethod("PrintMembers", BindingFlags.Instance | BindingFlags.NonPublic) is not null ? ["<<record>>"]
        : [];

    /// <summary>The public members as the diagrams write them; parameters with a default value may be left out.</summary>
    private static IEnumerable<string> Members(Type type)
    {
        foreach (var property in type.GetProperties())
        {
            yield return $"+{TypeName(new NullabilityInfoContext().Create(property))} {property.Name}";
        }

        foreach (var method in type.GetMethods().Where(m => !m.IsSpecialName))
        {
            var result = TypeName(new NullabilityInfoContext().Create(method.ReturnParameter));
            var names = method.GetParameters().Select(p => p.Name).ToArray();
            for (var shown = method.GetParameters().Count(p => !p.HasDefaultValue); shown <= names.Length; shown++)
            {
                yield return $"+{method.Name}({string.Join(", ", names.Take(shown))}){(method.IsStatic ? "$" : "")} {result}";
            }
        }
    }

    /// <summary>"int?", "List~Muscle~". The notation has no room for two type arguments, so a dictionary is only "Dictionary".</summary>
    private static string TypeName(NullabilityInfo info)
    {
        var type = Nullable.GetUnderlyingType(info.Type) ?? info.Type;
        var name = type == typeof(int) ? "int" : type == typeof(decimal) ? "decimal" : type == typeof(bool) ? "bool"
            : type == typeof(string) ? "string" : type.Name.Split('`')[0];
        var argument = info.GenericTypeArguments is [var only] ? $"~{TypeName(only)}~" : "";
        return name + argument + (info.ReadState == NullabilityState.Nullable ? "?" : "");
    }

    /// <summary>
    /// A solid line is named after the property that holds the other object or its key, and says how many there can be.
    /// A dashed line means the other type is in the public signatures or, when it says "извиква", is called in the code.
    /// </summary>
    private static void CheckClassLink(string file, GroupCollection link)
    {
        var arrow = link["arrow"].Value;
        if (arrow is "<|--" or "<|..")
        {
            // A hollow arrow points to the base class, or with a dashed line to the interface.
            var (parent, child) = (CoreType(link["left"].Value), CoreType(link["right"].Value));
            (arrow == "<|--" ? child.BaseType == parent : child.GetInterfaces().Contains(parent) && parent.IsInterface)
                .Should().BeTrue("{0} draws {1} as a kind of {2}", Path.GetFileName(file), child.Name, parent.Name);
            return;
        }

        var fromLeft = arrow is "*--" or "-->" or "..>";
        var (owner, other, count) = fromLeft
            ? (CoreType(link["left"].Value), CoreType(link["right"].Value), link["rightCount"].Value)
            : (CoreType(link["right"].Value), CoreType(link["left"].Value), link["leftCount"].Value);
        var label = link["label"].Value;
        var because = $"{Path.GetFileName(file)} draws {owner.Name} {arrow} {other.Name} {label}";

        if (arrow.Contains('.'))
        {
            if (label == "извиква")
            {
                var source = Directory.GetFiles(Path.Combine(RepoPaths.Root, "src", "Plate.Core"), owner.Name + ".cs", SearchOption.AllDirectories);
                File.ReadAllText(source.Single()).Should().Contain(other.Name + ".", because);
            }
            else
            {
                label.Should().BeEmpty(because);
                owner.GetProperties().Select(p => p.PropertyType)
                    .Concat(owner.GetMethods().SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType)))
                    .Should().Contain(t => Mentions(t, other), because);
            }

            return;
        }

        var property = owner.GetProperty(label);
        property.Should().NotBeNull(because);
        var type = property!.PropertyType;
        var many = type != typeof(string) && type.IsAssignableTo(typeof(IEnumerable));
        (Mentions(type, other) || label.EndsWith("Id", StringComparison.Ordinal)).Should().BeTrue(because);
        count.Should().Be(many ? "0..*" : new NullabilityInfoContext().Create(property).ReadState == NullabilityState.Nullable ? "0..1" : "1", because);
    }

    private static bool Mentions(Type type, Type other) =>
        type == other || type.GetElementType() == other || type.GetGenericArguments().Any(a => Mentions(a, other));

    [GeneratedRegex(@"^    (class )?(?<name>\w+)(?<open> \{)?$")]
    private static partial Regex Box();

    [GeneratedRegex(@"^    (?<left>\w+) (?<leftEnd>\S\S)--(?<rightEnd>\S\S) (?<right>\w+) : ""[^""]*""$")]
    private static partial Regex DatabaseLink();

    [GeneratedRegex(@"^    (?<left>\w+)( ""(?<leftCount>\S+)"")? (?<arrow><\|--|<\|\.\.|\*--|--\*|-->|<--|\.\.>|<\.\.)( ""(?<rightCount>\S+)"")? (?<right>\w+)( : (?<label>\w+))?$")]
    private static partial Regex ClassLink();

    [GeneratedRegex(@"\(.*?\)")]
    private static partial Regex Size();

    [GeneratedRegex(@"\d\d[a-z]?-[a-z-]+\.mmd")]
    private static partial Regex DiagramName();
}
