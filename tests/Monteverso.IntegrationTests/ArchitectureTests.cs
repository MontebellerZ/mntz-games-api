using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Monteverso.Games;
using Monteverso.Games.Checkers;
using Monteverso.Platform.Games;
using Monteverso.Platform.Lobby.Application;
using Xunit;

namespace Monteverso.Integration;

/// <summary>Boundaries that let a new game plug into the platform without changing it.</summary>
public sealed class ArchitectureTests
{
    static string Root([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    static readonly string Contract = typeof(IGame).Assembly.GetName().Name!;

    /// <summary>Assemblies the platform references that build on the game contract: every registered game.</summary>
    static Assembly[] GameAssemblies() => typeof(GameCatalog).Assembly.GetReferencedAssemblies().Select(Assembly.Load)
        .Where(assembly => assembly.GetReferencedAssemblies().Any(reference => reference.Name == Contract)).ToArray();

    [Fact]
    public void GamesDependOnlyOnTheContractAndTheContractOnlyOnTheRuntime()
    {
        Assert.All(typeof(IGame).Assembly.GetReferencedAssemblies(), dependency =>
            Assert.StartsWith("System.", dependency.Name, StringComparison.Ordinal));
        var games = GameAssemblies();
        Assert.Contains(typeof(CheckersGame).Assembly, games);
        Assert.All(games, game => Assert.All(game.GetReferencedAssemblies(), dependency =>
            Assert.True(dependency.Name == Contract || dependency.Name!.StartsWith("System.", StringComparison.Ordinal),
                $"{game.GetName().Name} depends on {dependency.Name}.")));
    }

    /// <summary>
    /// The platform may reference game assemblies only to register them; everything else goes through <see cref="IGame"/>.
    /// Migrations are exempt because they rewrite historical rows of specific games.
    /// </summary>
    [Fact]
    public void OnlyTheCompositionRootNamesAConcreteGame()
    {
        var games = GameAssemblies();
        var implementations = games.SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IGame).IsAssignableFrom(type)).ToArray();
        Assert.Contains(typeof(CheckersGame), implementations);
        string[] names =
        [
            .. games.Select(assembly => Regex.Escape(assembly.GetName().Name!) + @"\b"),
            .. implementations.Select(type => @"\b" + type.Name + @"\b"),
            .. implementations.Select(type => "\"" + Regex.Escape(((IGame)Activator.CreateInstance(type)!).Info.Id) + "\"")
        ];

        var api = Path.Combine(Root(), "src", "Monteverso.Api");
        string[] skipped = ["bin", "obj", Path.Combine("Infrastructure", "Persistence", "Migrations")];
        var offenders = Directory.EnumerateFiles(api, "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(api, file))
            .Where(file => !skipped.Any(dir => file.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            .Where(file => Regex.IsMatch(File.ReadAllText(Path.Combine(api, file)), string.Join('|', names), RegexOptions.IgnoreCase))
            .ToArray();
        Assert.Equal(["Program.cs"], offenders);
    }

    sealed class Listed(GameInfo info) : IGame
    {
        public GameInfo Info => info;
        public GameStep<string> Start(GameStart start) => throw new NotSupportedException();
        public GameStep<string> Act(GameContext<string> context, JsonElement action) => throw new NotSupportedException();
        public GameStep<string> Timeout(GameContext<string> context) => throw new NotSupportedException();
        public GameStep<string> Leave(GameContext<string> context) => throw new NotSupportedException();
        public object View(GameSight<string> sight) => throw new NotSupportedException();
    }

    static readonly GameMode Rated = new("5+0", "5 minutos", "Blitz", new(TimeSpan.FromMinutes(5), TimeSpan.Zero), 2, 4, 3);
    static readonly GameInfo Valid = new("jogo", "Jogo", "Modo", [Rated, Rated with { Id = "livre", RatingCategory = null, Clock = null }], ["Blitz"]);

    [Theory]
    [InlineData("id", "Jogo X: Id 'Jogo X' must be a lowercase slug of up to 32 characters.")]
    [InlineData("twice", "outro: registered twice.")]
    [InlineData("reconnect", "jogo: ReconnectWindow must be positive.")]
    [InlineData("modes", "jogo: Mode ids must be distinct.")]
    [InlineData("category", "jogo: Mode '5+0': rating category 'Rápidas' is not declared by the game.")]
    [InlineData("seats", "jogo: Mode '5+0': seats must satisfy 2 <= MinSeats <= MaxSeats <= 16.")]
    [InlineData("queue", "jogo: Mode '5+0': QueueSeats must be within the seat limits.")]
    [InlineData("clock", "jogo: Mode '5+0': the clock needs a positive initial time and a non-negative increment.")]
    public void CatalogRefusesInconsistentGamesAtStartup(string defect, string problem)
    {
        var broken = defect switch
        {
            "id" => Valid with { Id = "Jogo X" },
            "twice" => Valid with { Id = "outro" },
            "reconnect" => Valid with { ReconnectWindow = TimeSpan.Zero },
            "modes" => Valid with { Modes = [Rated, Rated] },
            "category" => Valid with { Modes = [Rated with { RatingCategory = "Rápidas" }] },
            "seats" => Valid with { Modes = [Rated with { MinSeats = 1 }] },
            "queue" => Valid with { Modes = [Rated with { QueueSeats = 5 }] },
            "clock" => Valid with { Modes = [Rated with { Clock = new(TimeSpan.Zero, TimeSpan.Zero) }] },
            _ => throw new ArgumentOutOfRangeException(nameof(defect))
        };

        var error = Assert.Throws<InvalidOperationException>(() =>
            new GameCatalog([new Listed(Valid with { Id = "outro" }), new Listed(broken)]));
        Assert.Equal(["Invalid game definitions:", problem], error.Message.Split(Environment.NewLine));
    }

    static readonly DateTimeOffset Now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <param name="mmrs">One ticket per player (a, b, c...) in queue order; "-" is a casual ticket without MMR.</param>
    [Theory]
    [InlineData(3, 0, "- - - - -", "abc")]
    [InlineData(4, 0, "- - - - - - - - -", "abcd efgh")]
    [InlineData(3, 0, "1000 1500 1040 1080 2000 1060", "acf")]
    [InlineData(3, 0, "1100 1000 1050 1300", "abc")]
    [InlineData(3, 0, "1000 1050 950 1000", "abd")]
    [InlineData(3, 0, "3000 1000 1020 1040", "bcd")]
    [InlineData(3, 9, "1000 1075 1150", "")]
    [InlineData(3, 10, "1000 1075 1150", "abc")]
    [InlineData(4, 89, "1000 3000 5000 7000", "")]
    [InlineData(4, 90, "1000 3000 5000 7000", "abcd")]
    public void QueueFormsTablesOfTheModeSizeAroundTheLongestWaitingTicket(int size, int waited, string mmrs, string expected)
    {
        var queue = mmrs.Split(' ').Select((mmr, i) => new QueueEntry(((char)('a' + i)).ToString(), Now.AddSeconds(-waited),
            mmr == "-" ? null : double.Parse(mmr, CultureInfo.InvariantCulture))).ToList();
        var tables = Matchmaker.Groups(queue, size, Now);
        Assert.Equal(expected, string.Join(' ', tables.Select(table => string.Concat(table))));
    }
}
