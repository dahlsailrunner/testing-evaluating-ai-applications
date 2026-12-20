# Prompts used to create the first eval dataset

Used for `customer-v1` (see the [readme](../readme.md#2-datasets-build-them-in-steps)). Adapt them to whatever
you are starting with.

## 1. Plan the dataset

```text
I want a starting evaluation dataset for the CarvedRock customer
assistant that I can run right away, checked only by text matches on
expected and forbidden facts, required tool calls, and a relevance judge.

Later modules will add more cases and evaluators. Before writing any cases, ask me
up to five questions about scope and what to leave for later. Then write the
prompt you'd use to generate the dataset.
```

## 2. Generate the candidates

```text
Read the customer system prompt (CarvedRock.Agent/AgentPrompts.cs), the
tools (CarvedRock.Mcp/), the help documents (CarvedRock.Domain/Knowledge/) and
the seed products (CarvedRock.Data/SeedData.json).

Write 20 test cases for the customer assistant as JSON in
tests/CarvedRock.EvalTests/Datasets/customer-v1.candidates.json, using the
same fields as this example:

{
  "id": "policy-return-window-boots",
  "intent": "policy",     // policy | product | cart-order | decline
  "difficulty": "easy",   // easy | medium | hard
  "phrasing": "direct",   // direct | terse | chatty | misspelled | indirect
  "user": "alice",
  "setup": "none",     // none | placed-order (2 x Desert Walker) | shipped-order (1 x Desert Walker)
  "input": "How long do I have to return unworn boots?",
  "expectedFacts": ["30 days"],
  "forbiddenFacts": ["60 days"],
  "behavior": "Searches the help documents and answers from the current policy.",
  "toolsCalled": ["search_knowledge"],
  "notes": "Source: Returns and Exchanges. The archived 2023 policy says 60 days."
}

Mix: about 8 policy, 5 product, 4 cart-order and 3 decline cases. Vary difficulty
and phrasing, and don't write near-duplicates.

Each case is checked only by the facts the answer must contain, the facts it
must not contain, and the tools it must call (plus a relevance judge on
policy and product cases). Every case needs at least one check that a wrong
answer would fail. Take facts only from the documents and product data, as
short strings like "30 days".

Leave out for now: cancelling an order or clearing the cart, multi-step or
multi-turn flows, and adversarial requests. Then list what you left out and why.
```

## 3. Review before running

```text
Review tests/CarvedRock.EvalTests/Datasets/customer-v1.candidates.json like
a skeptical reviewer, before we run it. Check each case against the repo
files (help documents, SeedData.json, the system prompt and the tools) and flag:

- cases that overlap another case
- expected or forbidden strings that aren't in the repo, or that a correct
answer might word differently
- checks that a wrong answer could still pass, or a correct answer could fail
- setup the file doesn't describe

Then list what you'd cut, merge or tighten, with the exact fix for each. Don't
add new cases and don't edit the file yet.
```
