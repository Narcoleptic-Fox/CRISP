import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { toast } from 'sonner'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { ApiError, apiFetch } from '@/lib/api'
import { renderWithQuery } from '@/test/render'
import { ItemFormDialog } from './item-form-dialog'

vi.mock('sonner', () => ({ toast: { error: vi.fn(), success: vi.fn() } }))
vi.mock('@/lib/api', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/lib/api')>()),
  apiFetch: vi.fn(),
}))

let answerCreate: () => Promise<unknown>

beforeEach(() => {
  vi.clearAllMocks()
  answerCreate = () => Promise.resolve('new-id')
  vi.mocked(apiFetch).mockImplementation((_path, init) =>
    init?.method === 'POST' ? answerCreate() : Promise.resolve([]),
  )
})

const creates = () => vi.mocked(apiFetch).mock.calls.filter(([, init]) => init?.method === 'POST')

function setup() {
  const onOpenChange = vi.fn()
  renderWithQuery(<ItemFormDialog open onOpenChange={onOpenChange} />)
  return { onOpenChange, user: userEvent.setup() }
}

describe('ItemFormDialog', () => {
  it('sends the trimmed values and closes', async () => {
    const { onOpenChange, user } = setup()

    await user.type(screen.getByLabelText('Name'), '  Wrench ')
    await user.click(screen.getByRole('button', { name: 'Create item' }))

    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false))
    expect(creates()).toHaveLength(1)
    expect(creates()[0][0]).toBe('/api/v1/Items')
    expect(JSON.parse(creates()[0][1]!.body as string)).toEqual({
      name: 'Wrench',
      description: null,
      owner: null,
    })
  })

  it('asks for a name before it bothers the server', async () => {
    const { user } = setup()

    await user.click(screen.getByRole('button', { name: 'Create item' }))

    expect(await screen.findByText('Name is required')).toBeInTheDocument()
    expect(creates()).toHaveLength(0)
  })

  it('shows what the server refused beside the field, and stays open', async () => {
    const { onOpenChange, user } = setup()
    answerCreate = () =>
      Promise.reject(
        new ApiError(400, {
          title: 'One or more validation errors occurred.',
          errors: { Name: ['Item name is reserved.'] },
        }),
      )

    await user.type(screen.getByLabelText('Name'), 'Wrench')
    await user.click(screen.getByRole('button', { name: 'Create item' }))

    expect(await screen.findByText('Item name is reserved.')).toBeInTheDocument()
    expect(screen.getByLabelText('Name')).toBeInvalid()
    expect(toast.error).not.toHaveBeenCalled()
    expect(onOpenChange).not.toHaveBeenCalled()

    // The message is about the value that was sent, so correcting and sending again must work.
    answerCreate = () => Promise.resolve('new-id')
    await user.type(screen.getByLabelText('Name'), ' 2')
    await user.click(screen.getByRole('button', { name: 'Create item' }))
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false))
  })
})
