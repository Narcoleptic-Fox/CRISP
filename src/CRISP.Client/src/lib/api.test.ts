import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { ApiError, apiFetch } from './api'

vi.mock('@/auth/msalConfig', () => ({
  loginRequest: { scopes: [] },
  msalInstance: {
    getActiveAccount: () => ({ username: 'ann' }),
    acquireTokenSilent: async () => ({ accessToken: 'the-token' }),
  },
}))

const server = vi.fn<typeof fetch>()

beforeEach(() => {
  server.mockReset()
  vi.stubGlobal('fetch', server)
})

afterEach(() => vi.unstubAllGlobals())

it('signs the request and keeps the headers it was given', async () => {
  server.mockResolvedValue(Response.json({ id: 1 }))

  await expect(apiFetch('/api/x', { headers: { 'Content-Type': 'a/b' } })).resolves.toEqual({
    id: 1,
  })

  expect(server.mock.calls[0][1]?.headers).toEqual({
    'Content-Type': 'a/b',
    Authorization: 'Bearer the-token',
    Accept: 'application/json',
  })
})

it('answers a 204 with nothing instead of failing to parse it', async () => {
  server.mockResolvedValue(new Response(null, { status: 204 }))
  await expect(apiFetch('/api/x')).resolves.toBeUndefined()
})

it('carries the status and the problem the server described', async () => {
  server.mockResolvedValue(Response.json({ detail: 'Taken.' }, { status: 409 }))

  const error = await apiFetch('/api/x').catch((thrown: unknown) => thrown)

  expect(error).toBeInstanceOf(ApiError)
  expect(error).toMatchObject({ status: 409, body: { detail: 'Taken.' } })
})

// A load balancer answers with its own page when the server is down.
it('still reports the status when the body is not JSON', async () => {
  server.mockResolvedValue(new Response('<html>', { status: 502 }))
  await expect(apiFetch('/api/x')).rejects.toMatchObject({ status: 502, body: null })
})
