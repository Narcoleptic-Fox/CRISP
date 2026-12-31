import { renderHook, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { apiFetch } from '@/lib/api'
import { createWrapper } from '@/test/render'
import { useUploadItemFiles } from './useUploadFile'

vi.mock('@/lib/api', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/lib/api')>()),
  apiFetch: vi.fn(),
}))

const storage = vi.fn<typeof fetch>()
let uploadUrl: string

beforeEach(() => {
  uploadUrl = 'https://bucket.test/scratch/1.pdf?signed'
  storage.mockReset().mockImplementation(async () => new Response())
  vi.stubGlobal('fetch', storage)
  vi.mocked(apiFetch)
    .mockReset()
    .mockImplementation(async (path) =>
      path.endsWith('/upload')
        ? {
            scratchKey: 'scratch/1.pdf',
            upload: { url: uploadUrl, method: 'PUT', requiredHeaders: { 'Content-Type': 'a/b' } },
          }
        : {},
    )
})

afterEach(() => vi.unstubAllGlobals())

const manual = new File(['hello'], 'manual.pdf', { type: 'application/pdf' })
const paths = () => vi.mocked(apiFetch).mock.calls.map(([path]) => path)

async function upload(files: File[]) {
  const { result } = renderHook(() => useUploadItemFiles(), { wrapper: createWrapper() })
  result.current.mutate({ itemId: 'item-1', files })
  await waitFor(() => expect(result.current.isIdle || result.current.isPending).toBe(false))
  return result.current
}

describe('useUploadItemFiles', () => {
  it('sends the bytes to storage, then attaches the file by its scratch key', async () => {
    expect((await upload([manual])).isSuccess).toBe(true)

    expect(storage).toHaveBeenCalledExactlyOnceWith(uploadUrl, {
      method: 'PUT',
      headers: { 'Content-Type': 'a/b' },
      body: manual,
    })
    expect(paths()).toEqual(['/api/v1/Storage/upload', '/api/v1/Storage/attach'])
    expect(JSON.parse(vi.mocked(apiFetch).mock.calls[1][1]!.body as string)).toEqual({
      entityType: 'Item',
      entityId: 'item-1',
      scratchKey: 'scratch/1.pdf',
      originalFileName: 'manual.pdf',
    })
  })

  // Attaching anyway is what used to leave an entry with no file behind it.
  it('does not attach a file that storage refused', async () => {
    storage.mockResolvedValue(new Response(null, { status: 403 }))

    expect((await upload([manual])).isError).toBe(true)

    expect(paths()).toEqual(['/api/v1/Storage/upload'])
  })

  it('attaches without sending anything when storage is switched off', async () => {
    uploadUrl = ''

    expect((await upload([manual])).isSuccess).toBe(true)

    expect(storage).not.toHaveBeenCalled()
    expect(paths()).toContain('/api/v1/Storage/attach')
  })
})
