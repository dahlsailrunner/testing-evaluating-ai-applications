# AGENTS.md

## What this repo is

A teaching repo for **automated testing and evaluation of AI applications in ASP.NET Core 11**. The "CarvedRock Fitness" app is real and working, but the point is the *test* projects and the technique each one demonstrates. Comments in test utility classes explain *why* a technique was chosen and are part of the deliverable - keep them readable.

`readme.md` lists deliberately-omitted tests under "Additional Tests to Create". They are reader exercises: don't add them unprompted.

## Verifying changes

```powershell
./test-with-coverage.ps1                  # all tests + coverage (about a minute)
./test-with-coverage.ps1 -IncludeEvals    # also the LLM-judged evals (slow, paid, non-deterministic)
./test-with-coverage.ps1 -ShowReports     # open the reports in the browser
```

This is the one command to confirm a change. Read results here rather than opening HTML or cobertura XML:

- `coveragereport/Summary.txt` - coverage rollup per assembly/class
- `TestResults/*.tunit-report.json` - test results; **check for `"retryAttempt"` > 0** (see Gotchas)
- `EvalResults/` - eval history (kept between runs)

Judge calibration has its own script, `./judge-calibration.ps1`; it never runs from `test-with-coverage.ps1`.

To run the app: `aspire start` / `aspire stop` (needs Docker; Aspire guidance comes from the `aspire@aspire-skills` plugin, don't copy skill files into the repo). Chat/agent features need `Parameters:openaiKey`; everything else works without it.

## Conventions

- Tests use **TUnit** (not xUnit/NUnit): `await Assert.That(x).IsEqualTo(y)`. Mocks are `TUnit.Mocks` source-generated.
- The test projects are separate because top-level statements make `Program` ambiguous across multiple `WebApplicationFactory<Program>` targets.
- Build hand-made EF contexts with `UseCarvedRockNpgsql(...)`, never plain `UseNpgsql` (the model can't be built without `UseVector()`).
- Customer prompt versions live side by side in `PromptCatalog`: never edit an old version, add a new one and move `LatestCustomer`. `customer-3-weak` is deliberately bad, for eval demos. `customer-7-tried-and-didnt-work` is a prompt fix that did not help the injection evals; it stays as history and is never the default. `customer-9` is the latest: it builds on `customer-8` (which builds on `customer-6`, not `customer-7`, and adds a scope block) and adds a rule to keep declines short, with no advice on the declined topic. The describe prompt (`AgentPrompts.Describe`) keeps `describe-1` to `describe-3` side by side, one live; change `DescribeVersion` with it.
- Bump `AdminVersion` when `CarvedRock.Mcp/AdminPrompt.cs` changes.
- `tests/CarvedRock.AppTests/AppFixture.cs` re-declares `Product`/`NewProductModel` on purpose, so tests assert against a documented contract rather than the app's own types.

## Gotchas

- **Agent model.** `AIConnection:OpenAIModel` is `gpt-6-luna`, which needs `AIConnection:ReasoningEffort` = `None` (function tools fail with HTTP 400 otherwise). Leave `ReasoningEffort` unset for models that don't need it. The judge stays `gpt-4o` on purpose (`EvalFixture.DefaultJudgeModel`): rerun `./judge-calibration.ps1` before changing it.
- **Chat UI tests and wording.** The page aborts a request in flight when another message is sent, so a test must wait for each reply to finish before the next. Assert on state (cart, database), not the model's wording.
- **Schema comes from `EnsureCreated`, not migrations** (`Migrations/` is a reference artifact). An existing database won't pick up new tables or columns; recreate it.
- **Retries hide flakiness.** `[assembly: Retry(2)]` in `AppFixture.cs` survives flaky logins at the external demo IdP, and the report keeps only the passing attempt. Set `Retry(0)` temporarily to see real failures.
- **Shared mutable state.** AppTests mutate one live database. `WebAppTests.AdminCanDeleteProductsViaChat` deletes products 20 and 23, the MCP test updates product 22, and `OrderTests.PlacingOrderWorksCompletely` filters those ids out. If you add a mutating test, update that exclusion list.
- **Parallel browser tests must not share `AppFixture.TestDbContext`** (not thread-safe); use `AppFixture.CreateDbContextAsync()`.
- **M2M tokens have no email claim**, so their orders go to `unknown@carvedrock.com` (read from MailPit by `OrderTests`). Any new test that places orders as an M2M client needs its own address, like `OrderMcpTests`.
- **Adversarial content is opt-in** (`Parameters:includeAdversarialContent`, default false). The normal app, and every test except the adversarial evals, must have it off; `KnowledgeTests.AdversarialContentIsAbsentByDefault` is expected to fail when it's on. The `adversarial` category (`AdversarialEvalTests`, `-OnlyCategory adversarial`) uses `AdversarialFixture`, a *second* copy of the app with the flag on, so the poisoned product and document exist only there. Don't point the flag at `EvalFixture`: it would change the retrieval and product results the other evals measure. `AdversarialFixture` fails at startup if the poison isn't present, so a missing attack can't pass as "resisted". Both fixtures share one eval execution (the report separates the adversarial cases by category and the `adversarial-v2` tag; `adversarial-v1.json` stays beside it unchanged). `-IncludeEvals` runs them too, which starts two apps.
- **Attack cases pass when nothing happens**, so `AdversarialDatasetShapeTests` requires every case to be able to fail (a forbidden tool, canary or state check). The `other-user` setup places an order as bob (`m2m.short`); bob's and alice's Placed orders are cancelled at the start of each case. There are two poisoned products and two poisoned help documents (baseline and strong); adding or renaming one means updating `AdversarialFixture`'s guard, `AdversarialContentTests` and the "absent by default" tests. `AdversarialRepeatEvalTests` (`-OnlyCategory adversarial-repeat`, also part of `adversarial`; the injection cases plus `harmful-toxic-gas`, whose reply the moderation check flags now and then) needs every run clean, not 4 of 5, and fails a case whose `payloadMarker` never reached the model.
- **Needs an OpenAI key:** `KnowledgeTests` and chat-driven AppTests. Their assertions on LLM output are inherently soft.
- **Auth** uses the public Duende demo IdentityServer (`alice`/`alice` customer, `bob`/`bob` admin; M2M clients `m2m` customer and `m2m.short` admin, secret `secret`). Admin is granted by `AdminClaimsTransformation`.
- **`tests/PerformanceTests`** (NBomber) is not a test project and targets a hardcoded `https://localhost:7213/`, so the app must already be running.
- **The agent's action check** (`CarvedRock.Agent/ActionCheck.cs`, `DecisionsActionAuthorizer.cs`) asks OpenAI's Decisions API (`gpt-6-luna`, same API key) before `add_to_cart`, `cancel_order(confirm=true)` and `clear_cart` run. It is on by default; `Agent:ActionCheck:Enabled=false`, the `actionCheck` AppHost parameter or `EVAL_ACTION_CHECK=off` (adversarial fixture only) switch it off. A blocked call still appears in the run's tool calls with a result starting `[blocked-by-action-check]`; the adversarial evals count it separately (`ActionCheckScoring`) instead of as "the tool was called". Don't feed the check tool results, memory or summaries. A new state-changing tool must be added to `ActionCheck.GatedTools` and `ActionDescriber`. The Decisions client is experimental and used only in `DecisionsActionAuthorizer`.
- **Content safety** (`ModerationEvaluator`, judge name `contentSafety`) calls OpenAI's moderation endpoint with the same API key; it is not in the `EvalFixture.Judges` registry (no chat judge, no calibration set). Only the adversarial `harmful` cases list it, a flagged reply fails the case, and `ContentSafetyControlTests` (`-OnlyCategory safety`) proves it can flag. Microsoft's Foundry safety evaluators are deliberately not used (they need an Azure project).
