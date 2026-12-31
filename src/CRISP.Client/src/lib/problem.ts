import type { FieldValues, Path, UseFormReturn } from 'react-hook-form'
import { toast } from 'sonner'
import { ApiError } from '@/lib/api'

// The parts of the server's ProblemDetails the client shows. `errors` is there when validation
// refused the request: the messages for each property, by the name the property has on the server.
interface Problem {
  title?: string
  detail?: string
  errors?: Record<string, string[]>
}

function problemOf(error: unknown): Problem {
  return error instanceof ApiError && error.body && typeof error.body === 'object'
    ? (error.body as Problem)
    : {}
}

/** A failure the client found itself, with a message written for the user. */
export class UserFacingError extends Error {}

/** The message to show for a failed action. Any other error is not written for the user. */
export function errorMessage(error: unknown, fallback: string): string {
  if (error instanceof UserFacingError) return error.message
  const { detail, errors, title } = problemOf(error)
  const messages = Object.values(errors ?? {}).flat()
  return detail ?? (messages.length > 0 ? messages.join(' ') : (title ?? fallback))
}

/**
 * Shows why the server refused a form: on the fields it named, and in a toast for everything else.
 */
export function showFormError<TValues extends FieldValues>(
  form: UseFormReturn<TValues>,
  error: unknown,
  fallback: string,
): void {
  const values = form.getValues()
  const unplaced: string[] = []
  let placed = false

  for (const [property, messages] of Object.entries(problemOf(error).errors ?? {})) {
    const name = property.charAt(0).toLowerCase() + property.slice(1)
    if (name in values) {
      const options = { shouldFocus: !placed }
      form.setError(name as Path<TValues>, { type: 'server', message: messages.join(' ') }, options)
      placed = true
    } else {
      unplaced.push(...messages)
    }
  }

  if (unplaced.length > 0) toast.error(unplaced.join(' '))
  else if (!placed) toast.error(errorMessage(error, fallback))
}
