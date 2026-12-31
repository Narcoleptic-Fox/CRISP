import { screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, expect, it, vi } from 'vitest'
import { ApiError, apiFetch } from '@/lib/api'
import { renderWithQuery } from '@/test/render'
import { UserFormDialog } from './user-form-dialog'

vi.mock('@/lib/api', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/lib/api')>()),
  apiFetch: vi.fn(),
}))

beforeEach(() => {
  vi.mocked(apiFetch).mockReset()
})

// Two names of 50 characters each pass the form, but "Last, First" is then over the server's limit
// of 100, so this is a refusal a person can really run into.
it('shows a refused username on the last name, since the form has no username field', async () => {
  vi.mocked(apiFetch).mockImplementation(() =>
    Promise.reject(
      new ApiError(400, { errors: { Username: ['Username cannot exceed 100 characters.'] } }),
    ),
  )
  const user = userEvent.setup()
  renderWithQuery(<UserFormDialog open onOpenChange={vi.fn()} />)

  await user.type(screen.getByLabelText('First name'), 'a'.repeat(50))
  await user.type(screen.getByLabelText('Last name'), 'b'.repeat(50))
  await user.type(screen.getByLabelText('Email'), 'ann@crisp.test')
  await user.click(screen.getByRole('button', { name: /create user/i }))

  expect(await screen.findByText('Username cannot exceed 100 characters.')).toBeInTheDocument()
  expect(screen.getByLabelText('Last name')).toBeInvalid()
  expect(screen.getByLabelText('First name')).toBeValid()
})
