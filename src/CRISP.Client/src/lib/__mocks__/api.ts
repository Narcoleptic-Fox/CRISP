import { vi } from 'vitest'

// What `vi.mock('@/lib/api')` puts in place of the API layer: the real error type, and an `apiFetch`
// that each test gives its answers. It resets before every test (see vitest.config.ts).
export const { ApiError } = await vi.importActual<typeof import('../api')>('../api')
export const apiFetch = vi.fn()
