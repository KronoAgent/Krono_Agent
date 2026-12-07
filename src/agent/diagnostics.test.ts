import { expect, it } from 'vitest'
import { describeFailure } from './diagnostics'

it('includes the provider’s specific error alongside the friendly explanation', () => {
  const error = new Error('Provider request failed', {
    cause: Object.assign(new Error('The requested model could not allocate memory.'), { status: 503 }),
  })
  expect(describeFailure(error, 'run')).toMatchObject({
    code: 'provider-unavailable',
    detail: 'HTTP 503\nThe requested model could not allocate memory.',
  })
})

it('omits provider messages that echo credentials or request data', () => {
  const credential = 'fixture-private-value'
  const rejected = Object.assign(new Error('Rejected ' + credential), { status: 401 })
  expect(describeFailure(rejected, 'test', credential).detail).toBe('HTTP 401')
  expect(describeFailure(new Error('Unexpected value: ' + credential), 'run', credential).detail).toBeUndefined()
  expect(describeFailure(new Error('Request body: {"content":"private"}'), 'run').detail).toBeUndefined()
})
