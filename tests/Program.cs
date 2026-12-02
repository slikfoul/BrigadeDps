using BrigadeDps;
using System.Text.Json;

int checks = 0;
void Assert(bool condition, string label) { if (!condition) throw new Exception(label); checks++; }
void Equal(double expected, double actual, string label) => Assert(Math.Abs(expected - actual) < .000001, $"{label}: {actual} != {expected}");
Assert(default(DpsDisplayMode) == DpsDisplayMode.Rolling, "Rolling remains the default mode");
Equal(25, DpsDisplay.Select(DpsDisplayMode.Rolling, 25, 10).Value, "Rolling mode preserves the recent damage rate");
Equal(10, DpsDisplay.Select(DpsDisplayMode.Game, 25, 10).Value, "Game mode selects the native value rather than a run average");
Assert(DpsDisplay.Select(DpsDisplayMode.Game, 25, null) == null, "Older hosts cannot silently fall back to a different formula");
Equal(0, DpsDisplay.Select(DpsDisplayMode.Game, 25, 0).Value, "A real native zero is available data");
Equal(12.5, DpsDisplay.NativeValue(12.5, 500, 40).Value, "Finite native values are preserved exactly");
Equal(0, DpsDisplay.NativeValue(double.NaN, 0, 0).Value, "New unused spell handles native zero divided by zero");
Assert(DpsDisplay.NativeValue(double.PositiveInfinity, 10, 0) == null, "Invalid nonzero native damage rate is unavailable");
Assert(DpsDisplay.NativeValue(double.NaN, 10, 3) == null, "Invalid native sample cannot enter JSON");
Assert(DpsDisplay.NativeValue(-1, 10, 3) == null, "Negative native rate is unavailable");
Equal(30, DpsDisplay.Sum(new double?[] { 10, 20, 0 }).Value, "Player game rate sums all equipped spells");
Assert(DpsDisplay.Sum(new double?[] { 10, null }) == null, "A partial spell set is not presented as a complete player rate");
Assert(DpsDisplay.Sum(Array.Empty<double?>()) == null, "An absent native spell set is unavailable");
Assert(DpsDisplay.Sum(new double?[] { double.MaxValue, double.MaxValue }) == null, "Overflow cannot enter JSON");
var nativePayload = new MeterSnapshot { Players = new() { new PlayerScore {
    Id = 1, Dps = 50, GameDps = 15, Spells = new() { new SpellScore { Spell = 4, Dps = 50, GameDps = 15 } }
} } };
var nativeRoundtrip = JsonSerializer.Deserialize<MeterSnapshot>(JsonSerializer.Serialize(nativePayload));
Equal(15, nativeRoundtrip.Players[0].GameDps.Value, "Native player DPS survives transport");
Equal(15, nativeRoundtrip.Players[0].Spells[0].GameDps.Value, "Native spell DPS survives transport");
Equal(50, nativeRoundtrip.Players[0].Spells[0].Dps, "Native transport leaves rolling values intact");
var oldPayload = JsonSerializer.Deserialize<MeterSnapshot>("{\"Protocol\":2,\"Players\":[{\"Id\":1,\"Dps\":50,\"Spells\":[{\"Spell\":4,\"Dps\":50}]}]}");
Assert(oldPayload.Players[0].GameDps == null && oldPayload.Players[0].Spells[0].GameDps == null, "Legacy packets identify missing native data");
Assert(UiText.Translate("Как в игре", "en-US") == "Game value", "Native mode has an English label");
// The damage meter can join mid-run, miss events, and receive fresh snapshots
// after a new cycle. Native cumulative totals must not become recent hit damage.
var nativeTotals = new GameDamageTotals();
var loopLedger = new BattleLedger();
loopLedger.Identify(1, "one", "FFFFFF");
loopLedger.Record(1, 4, 100, 1199, false);
loopLedger.StartBoss(1198);
loopLedger.Record(1, 4, 20, 1200, true);
Assert(nativeTotals.Update(1, 437108300, new Dictionary<int, double> { [4] = 437108300 }), "Accept cumulative game damage");
var beforeLoop = loopLedger.Snapshot(1200, 10);
nativeTotals.Apply(beforeLoop);
Equal(437108300, beforeLoop.Players.Single().Damage, "Player damage comes from the game rather than observed hits");
Equal(437108300, beforeLoop.Players.Single().Spells.Single().Damage, "Spell damage matches native statistics");
Equal(12, beforeLoop.Players.Single().Dps, "Importing cumulative damage does not create a rolling DPS spike");
Equal(20, beforeLoop.Players.Single().BossDamage, "Native run damage does not alter boss damage");
Equal(10, beforeLoop.Players.Single().BossDps, "Native run damage does not alter boss DPS");
loopLedger.FinishBoss(1200);
loopLedger.Record(1, 4, 80, 1201, false);
Assert(nativeTotals.Update(1, 437108380, new Dictionary<int, double> { [4] = 437108380 }), "Next cycle updates cumulative game damage");
var afterLoop = loopLedger.Snapshot(1201, 10);
nativeTotals.Apply(afterLoop);
Equal(437108380, afterLoop.Players.Single().Damage, "Next loop retains all previous damage");
Equal(20, afterLoop.Players.Single().Dps, "Rolling DPS spans a cycle boundary without resetting");
Equal(437108380, afterLoop.Players.Single().Spells.Single().Damage, "Spell totals remain cumulative after a loop");
var later = loopLedger.Snapshot(1220, 10);
nativeTotals.Apply(later);
Equal(0, later.Players.Single().Dps, "Rolling window still expires normally");
Equal(437108380, later.Players.Single().Damage, "Game totals survive an expired rolling window");
Equal(10, later.Players.Single().BossDps, "Finished boss DPS remains frozen across loops");
Assert(nativeTotals.Update(2, 624549000, new Dictionary<int, double> { [5] = 187440700, [6] = 437108300 }), "Native stats can recover a player with no observed hits");
nativeTotals.Apply(later);
Assert(later.Players[0].Id == 2, "Players are sorted by native cumulative damage");
Assert(later.Players[0].Spells[0].Spell == 6, "Spells are sorted by native cumulative damage");
Equal(0, later.Players[0].Spells[0].Dps, "A recovered spell has no invented recent damage");
Equal(624549000, later.Players[0].Spells.Sum(x => x.Damage), "Recovered spell totals are complete");
Assert(!nativeTotals.Update(1, double.NaN, new Dictionary<int, double>()), "Reject invalid native player damage");
Assert(!nativeTotals.Update(1, 1, new Dictionary<int, double> { [4] = double.PositiveInfinity }), "Reject invalid native spell damage atomically");
Assert(!nativeTotals.Update(1, -1, new Dictionary<int, double>()), "Reject negative native damage");
nativeTotals.Apply(later);
Equal(437108380, later.Players.Single(x => x.Id == 1).Damage, "Invalid sample preserves the last valid native total");
var nativeDamageRoundtrip = JsonSerializer.Deserialize<MeterSnapshot>(JsonSerializer.Serialize(later));
Equal(437108300, nativeDamageRoundtrip.Players.Single(x => x.Id == 2).Spells.Single(x => x.Spell == 6).Damage, "Cumulative spell damage reaches clients over the existing protocol");
loopLedger.Clear(); nativeTotals.Clear();
var nextRun = loopLedger.Snapshot(0, 10); nativeTotals.Apply(nextRun);
Assert(nextRun.Players.Count == 0, "A genuinely new run clears native and observed damage together");
Assert(nativeTotals.Update(1, 0, new Dictionary<int, double> { [4] = 0 }), "New run accepts zero native totals");
loopLedger.Record(1, 4, 12, 1, false);
nextRun = loopLedger.Snapshot(1, 10); nativeTotals.Apply(nextRun);
Equal(0, nextRun.Players.Single().Damage, "A native zero is not replaced by fallback observed damage");
Equal(12, nextRun.Players.Single().Dps, "Native zero does not change the rolling mode");
var longBoss = new BattleLedger();
longBoss.Identify(1, "one", "FFFFFF");
longBoss.Identify(2, "idle", "FFFFFF");
longBoss.StartBoss(100);
Equal(0, longBoss.Snapshot(100, 10).Players[0].BossDps, "Boss starts with finite zero DPS");
longBoss.Record(1, 4, 600, 101, true);
longBoss.Record(1, 4, 900, 115, false);
Equal(30, longBoss.Snapshot(120, 10).Players.Single(p => p.Id == 1).BossDps, "Boss DPS retains hits older than the rolling interval and excludes adds");
Equal(30, longBoss.Snapshot(120, 1).Players.Single(p => p.Id == 1).BossDps, "Boss DPS is independent of the host rolling interval");
longBoss.Record(1, 4, 600, 161.1, true);
Equal(12, longBoss.Snapshot(200, 60).Players.Single(p => p.Id == 1).BossDps, "Boss DPS retains all damage after ring buffer wrap");
Equal(0, longBoss.Snapshot(200, 10).Players.Single(p => p.Id == 1).Dps, "Party DPS still expires normally");
Equal(0, longBoss.Snapshot(200, 10).Players.Single(p => p.Id == 2).BossDps, "Idle teammate has zero boss DPS");
longBoss.FinishBoss(220);
var completedBoss = longBoss.Snapshot(1000, 10);
Equal(10, completedBoss.Players.Single(p => p.Id == 1).BossDps, "Full fight DPS freezes at death even after a damage-free final interval");
Equal(120, completedBoss.BossSeconds, "Full boss lifetime remains frozen");
var bossRoundtrip = JsonSerializer.Deserialize<MeterSnapshot>(JsonSerializer.Serialize(completedBoss));
Equal(10, bossRoundtrip.Players.Single(p => p.Id == 1).BossDps, "Full fight boss DPS survives network transport");
longBoss.StartBoss(1100);
Equal(0, longBoss.Snapshot(1100, 10).Players.Single(p => p.Id == 1).BossDps, "Only a new boss resets encounter DPS");
longBoss.Record(1, 4, 100, 1101, true);
Equal(10, longBoss.Snapshot(1110, 10).Players.Single(p => p.Id == 1).BossDps, "Next boss uses its own damage and start time");
var data = new BattleLedger();
data.Identify(1, "one", "FF0000"); data.Identify(2, "two", "00FF00"); data.Identify(3, "idle", "FFFFFF");
data.Record(1, 4, 120, 1, false);
data.Record(2, 5, 80, 2, false);
var state = data.Snapshot(10, 10);
Assert(state.Players.Count == 3, "Zero-damage teammates are included");
Equal(12, state.Players.Single(p => p.Id == 1).Dps, "10-second DPS");
Equal(0, data.Snapshot(11, 10).Players.Single(p => p.Id == 1).Dps, "Expired hit leaves window");
Equal(120, data.Snapshot(11, 10).Players.Single(p => p.Id == 1).Damage, "Total survives window expiry");
data.StartBoss(20);
data.Record(1, 4, 300, 21, true); data.Record(2, 5, 100, 22, true);
data.Record(1, 7, 900, 23, false);
state = data.Snapshot(25, 10);
Equal(60, state.Players.Single(p => p.Id == 1).BossDps, "Boss DPS uses elapsed encounter time");
Equal(300, state.Players.Single(p => p.Id == 1).BossDamage, "Adds do not count as boss damage");
Equal(75, 100 * state.Players.Single(p => p.Id == 1).BossDamage / state.Players.Sum(p => p.BossDamage), "Boss share");
Equal(0, state.Players.Single(p => p.Id == 3).BossDamage, "Zero boss contribution visible");
data.FinishBoss(25);
state = data.Snapshot(100, 10);
Equal(60, state.Players.Single(p => p.Id == 1).BossDps, "Boss DPS freezes after defeat");
Equal(5, state.BossSeconds, "Boss duration freezes");
Assert(!state.BossActive && state.HasBoss, "Finished boss remains available");
Equal(25, state.BossEndedAt.Value, "Boss death timestamp is retained");
var lifetime = new BossDisplayLifetime();
lifetime.Observe(data.Snapshot(25, 10), 1000);
Assert(lifetime.Show(1009.99, 10), "Boss totals remain visible for ten seconds after death");
Assert(!lifetime.Show(1010, 10), "Boss totals hide at the configured timeout");
lifetime.Observe(data.Snapshot(25, 10), 1015);
Assert(!lifetime.Show(1015, 10), "Frozen results and repeated packets do not restart the timeout");
Assert(lifetime.Show(1015, 30), "Increasing retention uses elapsed time since the same death");
Assert(!lifetime.Show(1000, 0), "Zero retention hides defeated boss immediately");
var lateViewer = new BossDisplayLifetime();
lateViewer.Observe(data.Snapshot(100, 10), 500);
Assert(!lateViewer.Show(500, 10), "Late viewer does not redisplay an expired boss");
var delayedViewer = new BossDisplayLifetime();
delayedViewer.Observe(data.Snapshot(28, 10), 500);
Assert(delayedViewer.Show(506.9, 10) && !delayedViewer.Show(507, 10), "Received death timestamp accounts for already elapsed time");
var legacy = new MeterSnapshot { HasBoss = true, BossActive = false };
var legacyViewer = new BossDisplayLifetime(); legacyViewer.Observe(legacy, 100);
Assert(legacyViewer.Show(109, 10) && !legacyViewer.Show(110, 10), "Older hosts fall back to receipt time");
lifetime.Observe(new MeterSnapshot(), 1020);
Assert(!lifetime.Show(1020, 3600), "New run clears displayed boss lifetime");
data.StartBoss(100);
lifetime.Observe(data.Snapshot(100, 10), 1030);
Assert(lifetime.Show(9999, 0), "Active boss remains visible regardless of retention");
Assert(data.Snapshot(100, 10).BossEndedAt == null, "New boss clears death timestamp");
data.FinishBoss(101);
lifetime.Observe(data.Snapshot(101, 10), 1040);
Assert(lifetime.Show(1049, 10) && !lifetime.Show(1050, 10), "Next boss gets an independent countdown");
data.StartBoss(100);
Equal(0, data.Snapshot(100, 10).Players.Sum(p => p.BossDamage), "Next boss resets boss totals");
Equal(1500, data.Snapshot(100, 10).Players.Sum(p => p.Damage), "Next boss preserves run total");
var invalid = new DamageSeries();
invalid.Add(1, double.NaN, 0); invalid.Add(1, double.PositiveInfinity, 0); invalid.Add(1, -5, 0);
Equal(0, invalid.Total, "Ignore invalid damage");
invalid.Add(1, 100, 0); invalid.Add(61.1, 50, 0);
Equal(5, invalid.Rate(61.1, 0, 10), "Ring wrap does not retain old damage");
var roundtrip = JsonSerializer.Deserialize<MeterSnapshot>(JsonSerializer.Serialize(state));
Equal(state.Players[0].BossDamage, roundtrip.Players[0].BossDamage, "Network payload round trip");
Equal(25, roundtrip.BossEndedAt.Value, "Death timestamp survives transport");
Assert(!VisibilityPolicy.Show(true, false, false, true), "Main menu hides even with saved results");
Assert(!VisibilityPolicy.Show(true, false, false, false), "Lobby hides");
Assert(VisibilityPolicy.Show(true, true, false, true), "Active run shows");
Assert(VisibilityPolicy.Show(true, false, true, true), "Results panel shows");
Assert(!VisibilityPolicy.Show(true, false, true, false), "Results preference respected");
Assert(!VisibilityPolicy.Show(false, true, false, true), "Disable respected");
data.Clear(); Assert(data.Snapshot(0, 10).Players.Count == 0 && !data.HasBoss, "New run clears previous data");
data.Record(1, 4, 100, 1, false);
data.Record(1, 5, 200, 5, false);
data.Record(1, -30, 50, 6, false);
var perSpell = data.Snapshot(10, 10).Players.Single();
Equal(10, perSpell.Spells.Single(s => s.Spell == 4).Dps, "First spell rolling DPS");
Equal(20, perSpell.Spells.Single(s => s.Spell == 5).Dps, "Second spell has independent DPS");
Equal(perSpell.Dps, perSpell.Spells.Sum(s => s.Dps), "Spell and non-spell DPS add up to player DPS");
Equal(350, perSpell.Damage, "Hidden non-spell damage stays in player total");
Assert(!perSpell.Spells.Where(s => UiText.IsSpell(s.Spell)).Any(s => s.Spell == -30), "Non-spell rows hidden");
Equal(0, data.Snapshot(11, 10).Players.Single().Spells.Single(s => s.Spell == 4).Dps, "Spell DPS expires independently");
Equal(20, data.Snapshot(11, 10).Players.Single().Spells.Single(s => s.Spell == 5).Dps, "Other spell stays in rolling window");
data.Record(1, 4, 40, 61.1, false);
Equal(4, data.Snapshot(61.1, 10).Players.Single().Spells.Single(s => s.Spell == 4).Dps, "Per-spell ring wrap");
var payload = data.Snapshot(61.1, 10);
roundtrip = JsonSerializer.Deserialize<MeterSnapshot>(JsonSerializer.Serialize(payload));
Assert(roundtrip.Protocol == 2, "Spell DPS transport version");
Equal(4, roundtrip.Players.Single().Spells.Single(s => s.Spell == 4).Dps, "Per-spell DPS survives transport");
Assert(UiText.Translate("Готово", "en-US") == "Done", "English UI follows game locale");
Assert(UiText.Translate("Готово", "ru-RU") == "Готово", "Russian UI follows game locale");
Assert(UiText.Translate("Готово", "fr") == "Done", "Other languages use English fallback");
Assert(UiText.SpellLabel("Крылья зари", true, true) == "КЗ", "Russian initials");
Assert(UiText.SpellLabel("Wings of Dawn", true, true) == "WOD", "English initials");
Assert(UiText.SpellLabel("Titan's Hammer", true, true) == "TH", "Apostrophe stays inside word");
Assert(UiText.SpellLabel("Крылья зари", true, false) == "Крылья зари", "Full name mode");
Assert(UiText.SpellLabel("Wings of Dawn", false, true) == "", "Icon-only mode takes priority");
foreach (bool right in new[] { false, true })
foreach (bool bottom in new[] { false, true })
{
    float originalX = right ? 1590 : 30, originalY = bottom ? 960 : 20;
    var ax = WindowAnchorAxis.Capture(originalX, 300, 1920, 6, right);
    var ay = WindowAnchorAxis.Capture(originalY, 100, 1080, 6, bottom);
    Assert(ax.FarEdge == right && ay.FarEdge == bottom, "Configured direction respected independently per axis");
    Equal(right ? 1390 : 30, ax.Resolve(500, 1920, 6), "Growth preserves chosen horizontal edge");
    Equal(bottom ? 760 : 20, ay.Resolve(300, 1080, 6), "Growth preserves chosen vertical edge");
    Equal(originalX, ax.Resolve(300, 1920, 6), "Shrink restores original horizontal edge");
    Equal(originalY, ay.Resolve(100, 1080, 6), "Shrink restores original vertical edge");
}
var farAnchor = WindowAnchorAxis.Capture(1590, 300, 1920, 6, true);
Equal(860, farAnchor.Resolve(400, 1280, 6), "Resolution change keeps proportional right margin");
Equal(6, farAnchor.Resolve(1908, 1920, 6), "Oversized growth is clamped inside the opposite edge");
Equal(1590, farAnchor.Resolve(300, 1920, 6), "Clamping does not destroy saved edge margin");
var movedLeft = WindowAnchorAxis.Capture(20, 300, 1920, 6, true);
Assert(movedLeft.FarEdge, "Dragging left preserves the configured leftward growth");
Equal(20, movedLeft.Resolve(300, 1920, 6), "Changing anchor does not jump at the same size");
var movedRight = WindowAnchorAxis.Capture(1590, 300, 1920, 6, false);
Assert(!movedRight.FarEdge, "Dragging right preserves the configured rightward growth");
Equal(1590, movedRight.Resolve(300, 1920, 6), "Right-side placement remains stable with a left anchor");
Equal(1414, movedRight.Resolve(500, 1920, 6), "Manual rightward growth is still limited by the screen");
Assert(UiText.Translate("УРОН", "en-US") == "DMG", "Compact English damage header");
Assert(UiText.Translate("УВС", "ru-RU") == "УВС", "Russian damage-per-second header");
Assert(UiText.Translate("УВС", "en") == "DPS", "English damage-per-second header");
Assert(UiText.Translate("Влево", "en") == "Left" && UiText.Translate("Вверх", "en") == "Up", "Growth direction localization");
foreach (float scale in new[] { .6f, 1f, 1.8f })
foreach (bool far in new[] { false, true })
foreach (float size in new[] { 100f, 900f, 1920 - 12 * scale })
{
    float padding = 6 * scale;
    float p = new WindowAnchorAxis(far, .15f).Resolve(size, 1920, padding);
    Assert(p >= padding - .001 && p + size <= 1920 - padding + .001, "Frame stays on screen at every scale and edge");
}
var questPayload = new MeterSnapshot { Quest = new QuestProgress
{
    Kind = QuestKind.Order,
    Players = new() { [0] = new QuestPlayerScore { Value = 4, Errors = 1 }, [42] = new QuestPlayerScore { Value = 2 } }
} };
string questJson = System.Text.Json.JsonSerializer.Serialize(questPayload);
var questCopy = System.Text.Json.JsonSerializer.Deserialize<MeterSnapshot>(questJson);
Assert(questCopy.Protocol == 2 && questCopy.Quest.IsValid(), "Quest extension keeps protocol 2 and round-trips");
Assert(questCopy.Quest.Players[0].Value == 4 && questCopy.Quest.Players[0].Errors == 1 &&
       questCopy.Quest.Players[42].Value == 2, "Quest amounts and errors remain per player");
Assert(System.Text.Json.JsonSerializer.Deserialize<MeterSnapshot>("{\"Protocol\":2}").Quest == null,
    "Old snapshots have no quest section");
Assert(!System.Text.Json.JsonSerializer.Serialize(new MeterSnapshot()).Contains("\"Quest\""),
    "Snapshots omit a closed quest");
Assert(!new QuestProgress { Kind = (QuestKind)2 }.IsValid(), "Boss objective uses the existing boss panel");
Assert(!new QuestProgress { Kind = QuestKind.Clean, Players = new() { [3] = new QuestPlayerScore { Value = 100.1 } } }.IsValid(),
    "Clean progress is capped at the size of the whole zone");
Assert(!new QuestProgress { Kind = QuestKind.Collect, Players = new() { [1] = new QuestPlayerScore { Value = -1 } } }.IsValid(),
    "Malformed quest counts are rejected");

var finishedQuest = new QuestProgress { Kind = QuestKind.Clean, Completed = true, RemainingSeconds = 10, EndedAt = 75 };
finishedQuest.Players[3] = new QuestPlayerScore { Value = 80 };
var finishedCopy = System.Text.Json.JsonSerializer.Deserialize<QuestProgress>(
    System.Text.Json.JsonSerializer.Serialize(finishedQuest));
Assert(finishedCopy.IsValid() && finishedCopy.Completed && finishedCopy.Players[3].Value == 80,
    "Final quest scores and lifetime survive transport");
finishedCopy.SetLocalDeadline(100);
Assert(finishedCopy.IsVisible(109.99) && !finishedCopy.IsVisible(110),
    "Final quest expires at ten real seconds");
Assert(finishedCopy.IsVisible(129.99, 30) && !finishedCopy.IsVisible(130, 30),
    "A local 30-second choice can outlast the host's 10-second transmission");
Assert(!finishedCopy.IsVisible(100, 0) && questCopy.Quest.IsVisible(100, 0),
    "A zero duration hides results and preserves an active quest");
var lateQuest = new QuestProgress { Kind = QuestKind.Clean, Completed = true, RemainingSeconds = 2.5, EndedAt = 75 };
lateQuest.SetLocalDeadline(110.1, finishedCopy);
Assert(lateQuest.IsVisible(109.99) && !lateQuest.IsVisible(110.1),
    "A delayed packet cannot show an expired result again");
Assert(lateQuest.IsVisible(129.99, 30) && !lateQuest.IsVisible(130, 30),
    "A delayed packet cannot extend a custom display duration");
Assert(questCopy.Quest.IsVisible(1000), "Active quests from older hosts need no retention data");
Assert(!new QuestProgress { Kind = QuestKind.Hunt, Completed = true, RemainingSeconds = 10.1 }.IsValid(),
    "Invalid quest retention is rejected");

Console.WriteLine($"PASS: {checks} checks (DPS, transport, quests, RU/EN, initials, edge growth, resizing bounds)");
