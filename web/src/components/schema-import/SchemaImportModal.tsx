import { useMutation } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { postApiV1ClassesByClassIdSchemasBySchemaIdImportMutation } from '../../api/generated/@tanstack/react-query.gen'
import type { ImportedSlotSuggestion } from '../../api/generated/types.gen'
import { problemDetail, problemStatus } from '../../lib/problem'
import { Modal } from '../Modal'
import { SpinnerIcon } from '../ui/icons'

const MAX_BYTES = 10 * 1024 * 1024

interface SchemaImportModalProps {
  classId: string
  schemaId: string
  onClose: () => void
  onImported: (slots: ImportedSlotSuggestion[]) => void
}

export function SchemaImportModal({
  classId,
  schemaId,
  onClose,
  onImported,
}: SchemaImportModalProps) {
  const [file, setFile] = useState<File | null>(null)
  const importMutation = useMutation(postApiV1ClassesByClassIdSchemasBySchemaIdImportMutation())

  const tooLarge = !!file && file.size > MAX_BYTES
  const error = tooLarge
    ? 'Filen må højst fylde 10 MB.'
    : importMutation.isError
      ? (problemDetail(importMutation.error) ?? 'Skemaet kunne ikke læses. Prøv igen.')
      : null

  // 402: a school without a subscription has used its free AI for the month.
  const canUpgrade = !tooLarge && problemStatus(importMutation.error) === 402

  return (
    <Modal isOpen onClose={onClose} title="Importer skema">
      <form
        onSubmit={(e) => {
          e.preventDefault()
          if (!file || tooLarge || importMutation.isPending) return
          importMutation.mutate(
            { path: { classId, schemaId }, body: { file } },
            // Here and not in useMutation: this one isn't called after Annuller has closed the dialog.
            { onSuccess: (data) => onImported(data.slots ?? []) }
          )
        }}
      >
        <div className="px-6 py-5 space-y-4">
          <p className="text-sm text-gray-600">
            Vælg klassens gamle skema som Excel (.xlsx), CSV eller PDF. Vi finder lektionerne, og du
            ser dem igennem, før de bliver tilføjet.
          </p>
          <input
            type="file"
            accept=".xlsx,.csv,.pdf"
            aria-label="Skemafil"
            data-testid="schema-import-file"
            disabled={importMutation.isPending}
            onChange={(e) => {
              importMutation.reset()
              setFile(e.target.files?.[0] ?? null)
            }}
            className="block w-full text-sm text-gray-600 file:mr-4 file:py-2.5 file:px-4 file:rounded-lg file:border-0 file:text-sm file:font-medium file:bg-brand-50 file:text-brand-700 hover:file:bg-brand-100"
          />
          {importMutation.isPending && (
            <p role="status" className="flex items-center gap-2 text-sm text-gray-700">
              <SpinnerIcon className="w-4 h-4 shrink-0" />
              Læser skemaet. Det tager som regel under et minut.
            </p>
          )}
          {canUpgrade && (
            <div
              role="alert"
              data-testid="schema-import-upgrade"
              className="rounded-xl border border-amber-300 bg-amber-50 px-4 py-3 text-sm text-amber-800"
            >
              {error}{' '}
              <Link to="/abonnement" className="font-medium underline hover:text-amber-900">
                Se abonnement
              </Link>
            </div>
          )}
          {error && !canUpgrade && (
            <p role="alert" data-testid="schema-import-error" className="text-sm text-red-600">
              {error}
            </p>
          )}
          <p className="text-xs text-gray-500">
            Filens tekst læses af en AI-model hos Scaleway i Frankrig (EU). Først fjerner vi
            telefonnumre, e-mails og navne på de medarbejdere og elever, der er oprettet her. I en
            scannet PDF kan et navn, der er svært at læse, slippe igennem. Vi gemmer ikke filen. AI
            kan lave fejl.
          </p>
        </div>
        <div className="px-6 py-4 border-t border-gray-100 flex justify-end gap-3">
          <button
            type="button"
            onClick={onClose}
            className="px-4 py-2 text-sm text-gray-600 hover:text-gray-900 transition-colors"
          >
            Annuller
          </button>
          <button
            type="submit"
            disabled={!file || tooLarge || importMutation.isPending}
            data-testid="schema-import-submit"
            className="px-4 py-2 text-sm bg-brand-600 text-white rounded-lg hover:bg-brand-700 disabled:opacity-50 disabled:cursor-not-allowed transition-colors"
          >
            {importMutation.isPending ? 'Læser...' : 'Læs skema'}
          </button>
        </div>
      </form>
    </Modal>
  )
}
