using System;
using System.Threading.Tasks;
using GameLibraryAnalytics.Core.Validation;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace GameLibraryAnalytics.Tests
{
    [TestFixture]
    public class DataLedgerValidationEngineTests
    {
        private TestLedgerDbContext _dbContext = null!;
        private DataLedgerValidationEngine _engine = null!;

        // Lightweight in-memory DbContext scoped specifically to GameRecord validation queries
        private class TestLedgerDbContext : DbContext
        {
            public TestLedgerDbContext(DbContextOptions<TestLedgerDbContext> options) : base(options) { }
            public DbSet<GameRecord> GameRecords => Set<GameRecord>();

            protected override void OnModelCreating(ModelBuilder modelBuilder)
            {
                modelBuilder.Entity<GameRecord>().HasKey(g => g.GameId);
            }
        }

        [SetUp]
        public void SetUp()
        {
            var options = new DbContextOptionsBuilder<TestLedgerDbContext>()
                .UseInMemoryDatabase(databaseName: $"GameLedgerAudit_{Guid.NewGuid()}")
                .Options;

            _dbContext = new TestLedgerDbContext(options);
            _engine = new DataLedgerValidationEngine(_dbContext);
        }

        [TearDown]
        public void TearDown()
        {
            _dbContext.Dispose();
        }

        // ==========================================================
        // 1. STACK-ALLOCATED PAYLOAD INVARIANT TESTS
        // ==========================================================

        [TestCase(101, 0.0, "Unplayed", true)]
        [TestCase(102, 14.5, "Active", true)]
        [TestCase(103, 42.0, "Completed", true)]
        [TestCase(104, 2.5, "Abandoned", true)]
        [TestCase(105, 0.1, "Unplayed", false)]
        [TestCase(106, 25.0, "unplayed", false)]
        public void ValidationPayload_IsStateValid_EnforcesHoursAndStatusInvariant(
            int gameId, double hoursPlayed, string status, bool expectedValid)
        {
            var payload = new ValidationPayload(gameId, hoursPlayed, status);

            bool result = payload.IsStateValid();

            Assert.That(result, Is.EqualTo(expectedValid));
        }

        // ==========================================================
        // 2. ZERO-ALLOCATION READONLYSPAN CSV PARSER TESTS
        // ==========================================================

        [Test]
        public void ParseAndValidateLine_ValidCsvPayload_ReturnsTrue()
        {
            ReadOnlySpan<char> validCsv = "402,Elden Ring,118.5,Completed".AsSpan();

            bool isValid = _engine.ParseAndValidateLine(validCsv);

            Assert.That(isValid, Is.True);
        }

        [Test]
        public void ParseAndValidateLine_ZeroHoursUnplayed_ReturnsTrue()
        {
            ReadOnlySpan<char> backlogCsv = "403,Metroid Prime,0.0,Unplayed".AsSpan();

            bool isValid = _engine.ParseAndValidateLine(backlogCsv);

            Assert.That(isValid, Is.True);
        }

        [Test]
        public void ParseAndValidateLine_PositiveHoursWithUnplayedStatus_ReturnsFalse()
        {
            ReadOnlySpan<char> corruptedCsv = "404,Binary Domain,3.4,Unplayed".AsSpan();

            bool isValid = _engine.ParseAndValidateLine(corruptedCsv);

            Assert.That(isValid, Is.False);
        }

        [Test]
        public void ParseAndValidateLine_WallpaperEngineUtility_BypassesAsExcludedRule()
        {
            ReadOnlySpan<char> utilityCsv = "999,Wallpaper Engine,512.0,Unplayed".AsSpan();

            bool isValid = _engine.ParseAndValidateLine(utilityCsv);

            Assert.That(isValid, Is.True);
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("MalformedLineWithoutCommas")]
        [TestCase("NotAnInt,Title,10.0,Active")]
        [TestCase("501,Title,NotADouble,Active")]
        [TestCase("502,MissingStatusColumn,12.0")]
        public void ParseAndValidateLine_MalformedOrEmptyInput_SafelyReturnsFalse(string rawInput)
        {
            bool isValid = _engine.ParseAndValidateLine(rawInput.AsSpan());

            Assert.That(isValid, Is.False);
        }

        // ==========================================================
        // 3. ASYNC RELATIONAL LEDGER AUDIT TESTS
        // ==========================================================

        [Test]
        public async Task ValidateBackendLedgerAsync_AllRecordsConsistent_ReturnsTrue()
        {
            _dbContext.GameRecords.AddRange(
                new GameRecord(1, "Chrono Trigger", 32.5, "Completed", "RPG"),
                new GameRecord(2, "Zero Wing", 0.0, "Unplayed", "Shmup"),
                new GameRecord(3, "Wallpaper Engine", 120.0, "Unplayed", "Utilities")
            );
            await _dbContext.SaveChangesAsync();

            bool ledgerValid = await _engine.ValidateBackendLedgerAsync();

            Assert.That(ledgerValid, Is.True);
        }

        [Test]
        public async Task ValidateBackendLedgerAsync_DetectsStateAnomalyInLedger_ReturnsFalse()
        {
            _dbContext.GameRecords.AddRange(
                new GameRecord(1, "Chrono Trigger", 32.5, "Completed", "RPG"),
                new GameRecord(2, "7 Days to Die", 4.2, "Unplayed", "Survival") // Invalid state
            );
            await _dbContext.SaveChangesAsync();

            bool ledgerValid = await _engine.ValidateBackendLedgerAsync();

            Assert.That(ledgerValid, Is.False);
        }
    }
}
