import { Modal } from './Modal'

interface DeleteLessonsDialogProps {
  /** How many lessons the save deletes, in the API's words. Null keeps the dialog closed. */
  message: string | null
  note?: string
  isSaving: boolean
  onConfirm: () => void
  onCancel: () => void
}

/** Asks before saving a lektionsstruktur that some lessons don't fit into. */
export function DeleteLessonsDialog({
  message,
  note,
  isSaving,
  onConfirm,
  onCancel,
}: DeleteLessonsDialogProps) {
  return (
    <Modal isOpen={message !== null} onClose={onCancel} title="Vil du slette lektioner?">
      <div className="px-6 py-5 space-y-4" data-testid="delete-lessons-dialog">
        <p className="text-sm text-gray-600">{message}</p>
        {note && <p className="text-sm text-gray-600">{note}</p>}
        <div className="flex justify-end gap-3 pt-2">
          <button
            type="button"
            onClick={onCancel}
            className="px-4 py-2 text-sm text-gray-700 border border-gray-300 rounded-lg hover:bg-gray-50 transition-colors"
            data-testid="delete-lessons-cancel"
          >
            Annuller
          </button>
          <button
            type="button"
            onClick={onConfirm}
            disabled={isSaving}
            className="px-4 py-2 text-sm bg-red-600 text-white rounded-lg hover:bg-red-700 disabled:opacity-50 disabled:cursor-not-allowed transition-colors"
            data-testid="delete-lessons-confirm"
          >
            {isSaving ? 'Gemmer...' : 'Gem og slet'}
          </button>
        </div>
      </div>
    </Modal>
  )
}
