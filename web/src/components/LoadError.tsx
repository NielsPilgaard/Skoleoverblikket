/** A failed load with a retry button, shown instead of an empty state that would claim there is no data. */
export function LoadError({
  message,
  onRetry,
  testId,
}: {
  message: string
  onRetry: () => void
  testId?: string
}) {
  return (
    <div
      role="alert"
      data-testid={testId}
      className="bg-red-50 border border-red-200 rounded-xl p-5 flex items-center justify-between gap-3"
    >
      <p className="text-red-700 text-sm font-medium">{message}</p>
      <button
        type="button"
        onClick={onRetry}
        className="text-sm px-3 py-1.5 bg-red-100 text-red-700 rounded-lg"
      >
        Prøv igen
      </button>
    </div>
  )
}
