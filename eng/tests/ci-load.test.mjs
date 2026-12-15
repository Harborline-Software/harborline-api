// CI load (owner, 2026-09-29): PR runs and the merge queue share one hosted-runner pool, so a PR run
// that a newer push has superseded is cancelled, and a PR labelled `stacked` skips its heavy PR jobs.
// Neither may touch a merge_group, push, schedule or workflow_dispatch run: the merge group still runs
// the full gate before anything lands, which is what makes a skipped-as-green PR context acceptable.
import assert from 'node:assert/strict'
import {readdirSync, readFileSync} from 'node:fs'
import {spawnSync} from 'node:child_process'
import {runInNewContext} from 'node:vm'
import path from 'node:path'
import test from 'node:test'

const dir = path.resolve(import.meta.dirname, '../../.github/workflows')
const read = file => readFileSync(path.join(dir, file), 'utf8').replaceAll('\r\n', '\n')
const jobText = (text, file, job) => {
  const block = text.split(`\n  ${job}:\n`)[1]?.split(/\n  [\w-]+:\n/)[0]
  assert.ok(block, `${file}: missing expected job ${job}`)
  return block
}
const guard = (text, file, job) => jobText(text, file, job).split(/\n    runs-on:/)[0]
const condition = (text, file, job) => {
  const header = guard(text, file, job) + '\n'
  const expression = header.match(/^    if: (?:>-\n((?:      .*\n)+)|(.+)$)/m)
  assert.ok(expression, `${file} ${job}: missing if condition`)
  return (expression[1] ?? expression[2]).trim()
}
// GitHub expression semantics, from the GitHub Actions expressions reference (Operators; contains):
// a property of a missing object is null; `==` is loose, comparing same-typed strings
// case-insensitively and otherwise coercing both sides to numbers (null -> 0, false -> 0, true -> 1,
// a string -> its JSON number or NaN, '' -> 0); contains() is false unless its search is an array
// holding the item or a string containing it.
const toNumber = value => value === null ? 0 : typeof value === 'boolean' ? Number(value)
  : typeof value === 'number' ? value : typeof value === 'string' ? (value.trim() === '' ? 0 : Number(value)) : NaN
const eq = (left, right) => {
  left ??= null; right ??= null
  if (typeof left === 'string' && typeof right === 'string') return left.toLowerCase() === right.toLowerCase()
  if (typeof left === typeof right) return left === right
  return toNumber(left) === toNumber(right)
}
const contains = (search, item) => Array.isArray(search) ? search.some(element => eq(element, item))
  : typeof search === 'string' && search.toLowerCase().includes(String(item).toLowerCase())
const selects = (expression, event, {draft = false, fork = false, stacked = false, prPayload = event === 'pull_request'} = {}) => {
  // A non-PR payload has no pull_request; its fields read as null, as they do in Actions. prPayload
  // forces one onto another event to model a hypothetical non-PR event that carries an eligible PR.
  const pullRequest = {draft, head: {repo: {full_name: fork ? 'fork/repo' : 'owner/repo'}}, labels: stacked ? ['stacked'] : []}
  const github = {event_name: event, repository: 'owner/repo', event: prPayload ? {pull_request: pullRequest} : {}}
  const js = expression
    .replaceAll('github.event.pull_request.labels.*.name', 'github.event.pull_request.labels')
    .replace(/\b(github|vars)((?:\.\w+)+)/g, (_, root, path) => root + path.replaceAll('.', '?.'))
    .replace(/([\w?.]+|'[^']*')\s*(==|!=)\s*([\w?.]+|'[^']*')/g, (_, left, op, right) => `${op === '!=' ? '!' : ''}eq(${left}, ${right})`)
  return Boolean(runInNewContext(js, {github, vars: {ACTIONS_ENABLED: 'true'}, contains, eq}))
}
const mutateJob = (text, file, job, from, to) => {
  const block = jobText(text, file, job)
  assert.ok(block.includes(from), `${file} ${job}: fixture target missing`)
  return text.replace(block, block.replace(from, to))
}

const STACKED = "!contains(github.event.pull_request.labels.*.name, 'stacked')"
// Each property may use dot or quoted index access; inspecting only the last
// segment misses valid mixed context paths such as github.event['pull_request'].
const propertyAccess = key => String.raw`(?:\s*\.\s*${key}\b|\s*\[\s*(?:'${key}'|"${key}")\s*\])`
const PR_LABELS = new RegExp(String.raw`\bgithub${['event', 'pull_request', 'labels'].map(propertyAccess).join('')}`)
const assertPrLabelReads = (text, file) => assert.doesNotMatch(
  text.replaceAll(STACKED, ''), PR_LABELS,
  `${file}: reads PR labels outside the negated stacked guard`,
)

// Ticket T-1336's literal inventory is the oracle, independent of workflow contents.
const heavy = {
  'verify.yml': ['verify-shared', 'verify-perf-hosted', 'verify-linux', 'stryker'],
  'packages.yml': ['protocol-lane-conformance', 'operator-cli-headless', 'pack-consume'],
  'strykerjs.yml': ['strykerjs'],
}
const assertHeavy = (text, file, job) => {
  const expression = condition(text, file, job)
  assert.equal(selects(expression, 'pull_request', {stacked: true}), false, `${file} ${job}: stacked PR`)
  assert.equal(selects(expression, 'pull_request', {draft: true}), false, `${file} ${job}: draft PR`)
  assert.equal(selects(expression, 'pull_request'), true, `${file} ${job}: ready PR`)
  if (job !== 'stryker') assert.equal(selects(expression, 'merge_group'), true, `${file} ${job}: merge group`)
}
const assertAggregate = text => {
  const block = jobText(text, 'verify.yml', 'verify')
  assert.equal(condition(text, 'verify.yml', 'verify'), 'always()')
  assert.match(block, /DRAFT: \$\{\{ github\.event\.pull_request\.draft \}\}/)
  const script = block.match(/^          # BEGIN hosted critical aggregate\n([\s\S]*?)^          # END hosted critical aggregate$/m)?.[1]
  assert.ok(script, 'verify.yml verify: missing aggregate script')
  const successful = {'verify-shared': {result: 'success'}, 'verify-linux': {result: 'success'},
    'verify-perf-hosted': {result: 'success'}, 'verify-macos': {result: 'skipped'}, 'verify-windows-hosted': {result: 'skipped'}}
  const run = (needs, draft = 'false') => {
    const result = spawnSync('bash', ['-e', '-c', script], {env: {PATH: process.env.PATH, NEEDS: JSON.stringify(needs), DRAFT: draft,
      NATIVE_POLICY: 'development-suspended', GITHUB_STEP_SUMMARY: '/dev/null'}, encoding: 'utf8'})
    assert.ifError(result.error)
    return result.status
  }
  assert.equal(run(successful), 0, 'verify: complete proof should pass')
  assert.notEqual(run(successful, 'true'), 0, 'verify: DRAFT=true must fail')
  for (const lane of ['verify-shared', 'verify-linux', 'verify-perf-hosted']) {
    assert.notEqual(run({...successful, [lane]: {result: 'skipped'}}), 0, `verify: skipped ${lane} must fail`)
    const missing = {...successful}; delete missing[lane]
    assert.notEqual(run(missing), 0, `verify: missing ${lane} must fail`)
  }
}
const assertStryker = text => {
  const header = guard(text, 'verify.yml', 'stryker')
  assert.match(header, /^    needs: \[verify\]$/m, 'verify.yml stryker: expected needs: [verify]')
  const expression = condition(text, 'verify.yml', 'stryker')
  assert.equal(selects(expression, 'pull_request'), true, 'stryker: ready same-repository PR')
  for (const scenario of [{draft: true}, {fork: true}, {stacked: true}]) {
    assert.equal(selects(expression, 'pull_request', scenario), false, `stryker: rejects ${JSON.stringify(scenario)}`)
  }
  assert.equal(selects(expression, 'merge_group'), false, 'stryker: real merge group')
  assert.equal(selects(expression, 'merge_group', {prPayload: true}), false, 'stryker: merge group with eligible PR payload')
  assert.equal(selects(expression, 'schedule'), false, 'stryker: schedule')
  assert.equal(selects(expression, 'workflow_dispatch'), false, 'stryker: dispatch')
}

test('every pull_request workflow cancels its superseded PR run and only that', () => {
  for (const file of readdirSync(dir).filter(name => /\.ya?ml$/.test(name))) {
    const text = read(file)
    if (!/^ {2}pull_request:/m.test(text)) continue
    const block = text.match(/^concurrency:\n((?: {2}.*\n)+)/m)?.[1]
    assert.ok(block, `${file}: no workflow-level concurrency`)
    assert.match(block, /group: .*github\.event\.pull_request\.number/, `${file}: the group is not keyed on the PR`)
    assert.match(block, /cancel-in-progress: \$\{\{ github\.event_name == 'pull_request' \}\}/, `${file}: cancels more than PR runs`)
  }
})

test('PR-guarded jobs and the required aggregate follow the cutover contract', () => {
  for (const [file, jobs] of Object.entries(heavy)) for (const job of jobs) assertHeavy(read(file), file, job)
  const text = read('verify.yml')
  for (const job of ['verify-macos', 'verify-windows-hosted']) {
    assert.equal(condition(text, 'verify.yml', job), "vars.ACTIONS_ENABLED == 'true' && github.event_name == 'workflow_dispatch'")
  }
  assertAggregate(text)
})

test('stryker needs the aggregate and selects only eligible PRs', () => assertStryker(read('verify.yml')))

for (const [name, job, from] of [
  ['stacked', 'verify-shared', STACKED],
  ['draft', 'verify-shared', 'github.event.pull_request.draft == false'],
]) test(`heavy job fixture rejects removal of ${name} guard`, () => {
  const text = read('verify.yml')
  assert.doesNotThrow(() => assertHeavy(text, 'verify.yml', job))
  const fixture = mutateJob(text, 'verify.yml', job, from, 'true')
  assert.throws(() => assertHeavy(fixture, 'verify.yml', job), new RegExp(`${name} PR`))
})

for (const job of ['verify-shared', 'verify-perf-hosted', 'verify-linux']) {
  test(`${job} fixture rejects removal of merge group clause`, () => {
    const text = read('verify.yml')
    assert.doesNotThrow(() => assertHeavy(text, 'verify.yml', job))
    const fixture = mutateJob(text, 'verify.yml', job, "github.event_name == 'merge_group' ||", '')
    assert.throws(() => assertHeavy(fixture, 'verify.yml', job), /merge group/)
  })
  // A merge group has no PR labels, so contains() is false and the negated stacked guard is true there:
  // hoisting it over the whole condition changes nothing for a merge group and must be accepted.
  test(`${job} fixture accepts stacked guard over merge group`, () => {
    const text = read('verify.yml')
    const expression = condition(text, 'verify.yml', job)
    const fixture = mutateJob(text, 'verify.yml', job, expression, `(${STACKED}) && (\n      ${expression}\n      )`)
    assert.doesNotThrow(() => assertHeavy(fixture, 'verify.yml', job))
  })
  // A merge group has no PR head repository, so null == github.repository is false (0 vs NaN):
  // hoisting the same-repository guard over the whole condition skips every merge group.
  test(`${job} fixture rejects same-repository guard over merge group`, () => {
    const text = read('verify.yml')
    assert.doesNotThrow(() => assertHeavy(text, 'verify.yml', job))
    const expression = condition(text, 'verify.yml', job)
    const sameRepository = 'github.event.pull_request.head.repo.full_name == github.repository'
    const fixture = mutateJob(text, 'verify.yml', job, expression, `(${sameRepository}) && (\n      ${expression}\n      )`)
    assert.throws(() => assertHeavy(fixture, 'verify.yml', job), /merge group/)
  })
}

test('aggregate fixture rejects removal of DRAFT=true refusal', () => {
  const text = read('verify.yml')
  assert.doesNotThrow(() => assertAggregate(text))
  const fixture = mutateJob(text, 'verify.yml', 'verify', '[ "$DRAFT" = "true" ]', 'false')
  assert.throws(() => assertAggregate(fixture), /DRAFT=true must fail/)
})

test('aggregate fixture rejects allowing missing critical proof', () => {
  const text = read('verify.yml')
  assert.doesNotThrow(() => assertAggregate(text))
  const fixture = mutateJob(text, 'verify.yml', 'verify', 'all(.result == "success")', 'all(.result == "success" or . == null)')
  assert.throws(() => assertAggregate(fixture), /missing verify-shared must fail/)
})

test('stryker fixture rejects a retired dependency', () => {
  const text = read('verify.yml')
  assert.doesNotThrow(() => assertStryker(text))
  const fixture = mutateJob(text, 'verify.yml', 'stryker', 'needs: [verify]', 'needs: [verify-windows-hosted]')
  assert.throws(() => assertStryker(fixture), /expected needs: \[verify\]/)
})

for (const [name, from] of [
  ['draft', 'github.event.pull_request.draft == false'],
  ['fork', 'github.event.pull_request.head.repo.full_name == github.repository'],
  ['stacked', STACKED],
  ['PR event', "github.event_name == 'pull_request'"],
]) test(`stryker fixture rejects removal of ${name} guard`, () => {
  const text = read('verify.yml')
  assert.doesNotThrow(() => assertStryker(text))
  const fixture = mutateJob(text, 'verify.yml', 'stryker', from, 'true')
  const message = name === 'PR event' ? /stryker: merge group/ : new RegExp(`stryker: rejects.*${name}`)
  assert.throws(() => assertStryker(fixture), message)
})

// Oracle: the GitHub Actions expressions reference (Operators: loose equality with null -> 0,
// boolean -> 0/1, non-numeric string -> NaN, case-insensitive strings; contains: true only for an
// array element or a substring). Literal expectations, independent of the workflows under test.
for (const [expression, event, expected] of [
  ["!contains(github.event.pull_request.labels.*.name, 'stacked')", 'merge_group', true],
  ['github.event.pull_request.draft == false', 'merge_group', true],
  ['github.event.pull_request.head.repo.full_name == github.repository', 'merge_group', false],
  ["github.event.pull_request.head.repo.full_name != 'owner/repo'", 'schedule', true],
  ["vars.ACTIONS_ENABLED == 'TRUE'", 'pull_request', true],
  ["!contains(github.event.pull_request.labels.*.name, 'stacked')", 'pull_request', true],
  ['github.event.pull_request.draft == false', 'pull_request', true],
]) test(`expression model follows GitHub semantics: ${event}: ${expression}`, () => {
  assert.equal(selects(expression, event), expected)
})

test('missing expected job identifies the workflow file and job', () => {
  const text = read('verify.yml')
  assert.doesNotThrow(() => guard(text, 'verify.yml', 'verify-shared'))
  const fixture = text.replace('\n  verify-shared:\n', '\n  removed-job:\n')
  assert.throws(() => guard(fixture, 'verify.yml', 'verify-shared'), error => {
    assert.ok(error instanceof assert.AssertionError)
    assert.match(error.message, /verify\.yml/)
    assert.match(error.message, /verify-shared/)
    return true
  })
})

test('PR labels are only read in negated stacked guards; runner outputs are independent', () => {
  // A merge_group, push, schedule or dispatch payload carries no pull_request labels: contains() is
  // false there, so the negation is true and the label cannot skip (or enable) anything outside a PR.
  for (const file of readdirSync(dir).filter(name => /\.ya?ml$/.test(name))) {
    const text = read(file)
    assertPrLabelReads(text, file)
  }
})

// Oracle: the owner contract above constrains PR labels, not runner-routing outputs.
test('PR-label contract accepts runner outputs and rejects unsafe PR-label reads', () => {
  const routing = 'labels: ${{ steps.route.outputs.labels }}\nruns-on: ${{ fromJSON(needs.workload-route.outputs.labels) }}'
  assert.doesNotThrow(() => assertPrLabelReads(routing, 'runner routing'))
  assert.doesNotThrow(() => assertPrLabelReads(`${routing}\nif: ${STACKED}`, 'stacked guard plus routing'))
  for (const unsafe of [
    "contains(github.event.pull_request.labels.*.name, 'stacked')",
    'github.event.pull_request.labels[0].name',
    "github.event.pull_request['labels'][0].name",
    'github . event . pull_request . labels[0].name',
    `${STACKED} || contains(github.event.pull_request.labels.*.name, 'run-heavy')`,
  ]) assert.throws(() => assertPrLabelReads(unsafe, 'unsafe fixture'), /reads PR labels outside/)
})

// Independently written GitHub index-access fixtures: each context segment can
// use bracket access, including mixed forms. None is an approved stacked guard.
for (const prLabels of [
  "github['event'].pull_request.labels",
  "github.event['pull_request'].labels",
  "github.event.pull_request['labels']",
  "github['event']['pull_request'].labels",
  "github['event'].pull_request['labels']",
  "github.event['pull_request']['labels']",
  "github['event']['pull_request']['labels']",
  "github [ 'event' ] . pull_request [ 'labels' ]",
]) test(`PR-label contract rejects index access: ${prLabels}`, () => {
  const unsafe = `contains(${prLabels}.*.name, 'run-heavy')`
  assert.throws(() => assertPrLabelReads(unsafe, 'index fixture'), /reads PR labels outside/)
  assert.throws(() => assertPrLabelReads(`${STACKED} || ${unsafe}`, 'guard plus index fixture'), /reads PR labels outside/)
})
