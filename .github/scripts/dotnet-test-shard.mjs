#!/usr/bin/env node
// Runs one shard of a .NET test project, so a suite whose tests must run serially inside one
// process (Api.Tests) can still use several processes locally or several runners in CI.
//
//   dotnet build projects/Api/Api.slnx -c Release
//   node .github/scripts/dotnet-test-shard.mjs projects/Api.Tests 1/8
//
// Classes are discovered from the built assembly and balanced by test count. The last shard is the
// negation of all the others, so a test the discovery regex misses still runs exactly once.
import { spawnSync } from 'node:child_process'
import { pathToFileURL } from 'node:url'

export function parseClasses(listing) {
  const counts = new Map()
  for (const line of listing.split(/\r?\n/)) {
    const match = /^\s+((?:\w+\.)+[\w+]+)\.\w+(?:\(.*)?$/.exec(line)
    if (match) counts.set(match[1], (counts.get(match[1]) ?? 0) + 1)
  }
  return counts
}

export function buildFilters(counts, total) {
  if (total === 1) return ['']
  const shards = Array.from({ length: total }, () => ({ size: 0, classes: [] }))
  const ordered = [...counts].sort((a, b) => b[1] - a[1] || (a[0] < b[0] ? -1 : 1))
  for (const [name, count] of ordered) {
    const target = shards.reduce((best, shard) => (shard.size < best.size ? shard : best))
    target.classes.push(name)
    target.size += count
  }
  const positive = shards.slice(0, -1)
  if (shards.some((shard) => shard.classes.length === 0)) {
    throw new Error(`Cannot split ${counts.size} test classes into ${total} shards`)
  }
  return [
    ...positive.map(({ classes }) => classes.map((c) => `FullyQualifiedName~${c}.`).join('|')),
    positive
      .flatMap(({ classes }) => classes)
      .map((c) => `FullyQualifiedName!~${c}.`)
      .join('&'),
  ]
}

function main() {
  const [project, shardArg, ...extra] = process.argv.slice(2)
  const [index, total] = (shardArg ?? '').split('/').map(Number)
  if (!project || !(index >= 1 && index <= total)) {
    console.error('Usage: dotnet-test-shard.mjs <project> <index>/<total> [extra dotnet test args]')
    process.exit(2)
  }
  const base = ['test', project, '--configuration', 'Release', '--no-build']
  const listed = spawnSync('dotnet', [...base, '--list-tests'], {
    encoding: 'utf8',
    maxBuffer: 64 * 1024 * 1024,
  })
  if (listed.status !== 0) {
    console.error(listed.stdout, listed.stderr)
    process.exit(listed.status ?? 1)
  }
  const counts = parseClasses(listed.stdout)
  const filter = buildFilters(counts, total)[index - 1]
  console.log(`Shard ${index}/${total} of ${counts.size} test classes in ${project}`)
  const run = spawnSync('dotnet', [...base, ...(filter ? ['--filter', filter] : []), ...extra], {
    stdio: 'inherit',
  })
  process.exit(run.status ?? 1)
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) main()
