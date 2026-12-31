import { renderHook, waitFor } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { Roles } from '@/api/roles'
import { ApiError, apiFetch } from '@/lib/api'
import { createWrapper } from '@/test/render'
import { useCanWrite, useCurrentUser } from './useCurrentUser'

vi.mock('@/lib/api', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/lib/api')>()),
  apiFetch: vi.fn(),
}))

// In braces: vitest runs whatever beforeEach returns as a cleanup, and would call the mock.
beforeEach(() => {
  vi.mocked(apiFetch).mockReset()
})

function setup() {
  return renderHook(() => ({ user: useCurrentUser(), canWrite: useCanWrite() }), {
    wrapper: createWrapper(),
  }).result
}

describe('useCurrentUser', () => {
  it.each([
    [{ isActive: true, role: Roles.Editor }, 'authorized'],
    [{ isActive: false, role: Roles.Editor }, 'deactivated'],
  ])('tells an active account from a deactivated one', async (account, status) => {
    vi.mocked(apiFetch).mockResolvedValue(account)
    const result = setup()
    await waitFor(() => expect(result.current.user.data?.status).toBe(status))
  })

  it('treats a 403 as an identity with no account, not as a failure', async () => {
    vi.mocked(apiFetch).mockImplementation(() =>
      Promise.reject(new ApiError(403, { code: 'unprovisioned' })),
    )
    const result = setup()
    await waitFor(() => expect(result.current.user.data?.status).toBe('unprovisioned'))
  })

  it('reports a server that is down as an error, so nobody is sent to the no-access page', async () => {
    vi.mocked(apiFetch).mockImplementation(() => Promise.reject(new ApiError(503, null)))
    const result = setup()
    await waitFor(() => expect(result.current.user.isError).toBe(true))
  })
})

describe('useCanWrite', () => {
  it.each([
    [Roles.Viewer, false],
    [Roles.Editor, true],
    [Roles.Admin, true],
  ])('answers for role %s once the account is known', async (role, expected) => {
    vi.mocked(apiFetch).mockResolvedValue({ isActive: true, role })
    const result = setup()

    expect(result.current.canWrite).toBe(false)
    await waitFor(() => expect(result.current.user.isSuccess).toBe(true))
    expect(result.current.canWrite).toBe(expected)
  })
})
