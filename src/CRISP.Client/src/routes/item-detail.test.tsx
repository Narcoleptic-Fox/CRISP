import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { beforeEach, expect, it, vi } from 'vitest'
import { apiFetch } from '@/lib/api'
import { renderWithQuery } from '@/test/render'
import { ItemDetailPage } from './item-detail'

// Replaced whole, because an app without sign-in has no roles to answer with.
vi.mock('@/auth/useCurrentUser', () => ({ useCanWrite: () => true }))
vi.mock('@/lib/api', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/lib/api')>()),
  apiFetch: vi.fn(),
}))

const answers: Record<string, unknown> = {
  '/api/v1/Items/1': { id: '1', name: 'Wrench', isActive: true, files: [] },
  '/api/v1/Storage/upload': { scratchKey: 'scratch/1', upload: { url: '' } },
}

beforeEach(() => {
  vi.mocked(apiFetch)
    .mockReset()
    .mockImplementation(async (path) => answers[path] ?? [])
})

// Picks a file the way a browser does: `files` is one live list, and clearing the input empties it.
// jsdom hands out a new list each time, so user.upload() cannot show code that reads it too late.
function pick(input: HTMLInputElement, name: string) {
  const live = [new File(['x'], name, { type: 'application/pdf' })]
  Object.defineProperty(input, 'files', { configurable: true, get: () => live })
  Object.defineProperty(input, 'value', {
    configurable: true,
    get: () => '',
    set: () => live.splice(0),
  })
  fireEvent.change(input)
}

it('keeps the files already picked when more are added, and attaches them all', async () => {
  const user = userEvent.setup()
  renderWithQuery(
    <MemoryRouter initialEntries={['/items/1']}>
      <Routes>
        <Route path="/items/:id" element={<ItemDetailPage />} />
      </Routes>
    </MemoryRouter>,
  )
  await user.click(await screen.findByRole('button', { name: /upload file/i }))
  const dialog = screen.getByRole('dialog')
  const input = dialog.querySelector<HTMLInputElement>('input[type=file]')!

  pick(input, 'manual.pdf')
  pick(input, 'drawing.pdf')

  expect(within(dialog).getByText('manual.pdf')).toBeInTheDocument()
  expect(within(dialog).getByText('drawing.pdf')).toBeInTheDocument()

  await user.click(within(dialog).getByRole('button', { name: 'Upload 2' }))

  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
  const attached = vi
    .mocked(apiFetch)
    .mock.calls.filter(([path]) => path === '/api/v1/Storage/attach')
    .map(([, init]) => JSON.parse(init!.body as string).originalFileName)
  expect(attached).toEqual(['manual.pdf', 'drawing.pdf'])
})
