import { fireEvent, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { expect, it, vi } from 'vitest'
import { apiFetch } from '@/lib/api'
import { renderWithQuery } from '@/test/render'
import { UserFormDialog } from './user-form-dialog'

vi.mock('@/lib/api')

function fill(firstName: string, lastName: string) {
  renderWithQuery(<UserFormDialog open onOpenChange={vi.fn()} />)
  for (const [label, value] of [
    ['First name', firstName],
    ['Last name', lastName],
    ['Email', 'ann@crisp.test'],
  ])
    fireEvent.change(screen.getByLabelText(label), { target: { value } })
  return userEvent.click(screen.getByRole('button', { name: /create user/i }))
}

it('sends the two names as one username', async () => {
  vi.mocked(apiFetch).mockResolvedValue('new-id')

  await fill('Ann', 'Lee')

  await vi.waitFor(() => expect(apiFetch).toHaveBeenCalled())
  const body = vi.mocked(apiFetch).mock.calls[0][1]!.body as string
  expect(JSON.parse(body)).toMatchObject({ username: 'Lee, Ann', email: 'ann@crisp.test' })
})

// 50 characters each are allowed, but "Last, First" is then 102 and the server takes 100.
it('refuses two names that are too long together', async () => {
  await fill('a'.repeat(50), 'b'.repeat(50))

  expect(await screen.findByText('First and last name are too long together')).toBeInTheDocument()
  expect(screen.getByLabelText('Last name')).toBeInvalid()
  expect(apiFetch).not.toHaveBeenCalled()
})
