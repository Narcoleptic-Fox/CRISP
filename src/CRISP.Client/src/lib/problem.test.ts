import { act, renderHook } from '@testing-library/react'
import { useForm } from 'react-hook-form'
import { toast } from 'sonner'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '@/lib/api'
import { errorMessage, showFormError } from './problem'

vi.mock('sonner', () => ({ toast: { error: vi.fn() } }))

beforeEach(() => {
  vi.mocked(toast.error).mockReset()
})

// The shape the server answers with when validation refuses a request.
function invalid(errors: Record<string, string[]>) {
  return new ApiError(400, { title: 'One or more validation errors occurred.', errors })
}

describe('errorMessage', () => {
  it('prefers what the server wrote for the caller', () => {
    const conflict = new ApiError(409, { title: 'Conflict', detail: "Item 'A' already exists." })
    expect(errorMessage(conflict, 'Could not save')).toBe("Item 'A' already exists.")
  })

  it('lists the validation messages instead of their generic title', () => {
    const error = invalid({ Name: ['Name is required.'], Owner: ['Owner is too long.'] })
    expect(errorMessage(error, 'Could not save')).toBe('Name is required. Owner is too long.')
  })

  it.each([new ApiError(502, null), new Error('network'), undefined])(
    'falls back when the server said nothing usable',
    (error) => expect(errorMessage(error, 'Could not save')).toBe('Could not save'),
  )
})

describe('showFormError', () => {
  function setup() {
    const { result } = renderHook(() => {
      const form = useForm({ defaultValues: { name: '', lastName: '' } })
      // Reading formState subscribes to it, as a rendered form does.
      return { form, errors: form.formState.errors }
    })
    return result
  }

  it('puts each message on the field it is about, and shows no toast', () => {
    const result = setup()

    act(() =>
      showFormError(
        result.current.form,
        invalid({ Name: ['Too short.', 'Not a word.'] }),
        'Failed',
      ),
    )

    expect(result.current.errors.name?.message).toBe('Too short. Not a word.')
    expect(toast.error).not.toHaveBeenCalled()
  })

  it('follows a server property to the field that stands for it', () => {
    const result = setup()

    act(() =>
      showFormError(result.current.form, invalid({ Username: ['Too long.'] }), 'Failed', {
        Username: 'lastName',
      }),
    )

    expect(result.current.errors.lastName?.message).toBe('Too long.')
  })

  it('does not lose a message about something the form does not show', () => {
    const result = setup()

    act(() =>
      showFormError(
        result.current.form,
        invalid({ Name: ['Bad.'], Id: ['Id is required.'] }),
        'Failed',
      ),
    )

    expect(result.current.errors.name?.message).toBe('Bad.')
    expect(toast.error).toHaveBeenCalledExactlyOnceWith('Id is required.')
  })

  it('shows a refusal that names no field in a toast', () => {
    const result = setup()

    act(() => showFormError(result.current.form, new ApiError(409, { detail: 'Taken.' }), 'Failed'))

    expect(result.current.errors).toEqual({})
    expect(toast.error).toHaveBeenCalledExactlyOnceWith('Taken.')
  })
})
