import assert from 'node:assert/strict'
import { test } from 'node:test'
import { buildFilters, parseClasses } from '../dotnet-test-shard.mjs'

const listing = `The following Tests are available:
    Api.Tests.BigTests.One
    Api.Tests.BigTests.Two(value: "a.b", other: 1)
    Api.Tests.BigTests.Three
    Api.Tests.MidTests.One
    Api.Tests.MidTests.Two
    Api.Tests.SmallTests.One
    A custom display name
`

test('parses classes and counts, ignoring headers and theory arguments', () => {
  assert.deepEqual(
    [...parseClasses(listing)],
    [
      ['Api.Tests.BigTests', 3],
      ['Api.Tests.MidTests', 2],
      ['Api.Tests.SmallTests', 1],
    ],
  )
})

test('last shard is the negation of the others, so nothing can be dropped', () => {
  assert.deepEqual(buildFilters(parseClasses(listing), 2), [
    'FullyQualifiedName~Api.Tests.BigTests.',
    'FullyQualifiedName!~Api.Tests.BigTests.',
  ])
})

test('a single shard has no filter, and too many shards is an error', () => {
  assert.deepEqual(buildFilters(parseClasses(listing), 1), [''])
  assert.throws(() => buildFilters(parseClasses(listing), 4), /Cannot split/)
})
