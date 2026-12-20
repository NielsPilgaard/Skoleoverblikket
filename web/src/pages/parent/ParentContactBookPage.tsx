import { useState, useEffect, useRef } from 'react'
import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query'
import { usePageTitle } from '../../hooks/usePageTitle'
import { formatMessageTime, truncate } from '../../lib/messageFormat'
import {
  getApiV1ContactThreads,
  getApiV1ContactThreadsByThreadIdMessages,
  getApiV1ContactThreadsStaffOptionsByStudentId,
  postApiV1ContactThreadsByThreadIdRead,
  postApiV1ContactThreadsByThreadIdMessages,
  postApiV1ContactThreads,
  getApiV1ParentsMe,
} from '../../api/generated/sdk.gen'
import type { ContactThreadsControllerNotifyStaffOptionDto } from '../../api/generated/types.gen'

interface ContactThreadDto {
  id: string
  studentId: string
  studentName: string
  lastMessageBody?: string
  lastMessageSentAt?: string
  lastMessageSenderType?: 'Parent' | 'Staff'
  unreadCount: number
}

interface ContactMessageDto {
  id: string
  senderType: 'Parent' | 'Staff'
  senderId: string
  senderName: string
  body: string
  sentAt: string
  readAt?: string
}

interface PagedResult<T> {
  items: T[]
  total: number
  page: number
  pageSize: number
}

interface ParentStudentDto {
  studentId?: string
  studentName?: string | null
}

interface NotifyStaffPickerProps {
  studentId: string | null
  selectedIds: string[]
  onChange: (ids: string[]) => void
}

function NotifyStaffPicker({ studentId, selectedIds, onChange }: NotifyStaffPickerProps) {
  const [search, setSearch] = useState('')

  const { data: options = [] } = useQuery({
    queryKey: [{ _id: 'getApiV1ContactThreadsStaffOptionsByStudentId', path: { studentId } }],
    queryFn: async () => {
      const { data } = await getApiV1ContactThreadsStaffOptionsByStudentId({
        path: { studentId: studentId! },
        throwOnError: false,
      })
      return data ?? ([] as ContactThreadsControllerNotifyStaffOptionDto[])
    },
    enabled: !!studentId,
  })

  const filtered = options.filter((o) => o.name.toLowerCase().includes(search.toLowerCase()))
  const relevant = filtered.filter((o) => o.isRelevant).sort((a, b) => a.name.localeCompare(b.name))
  const rest = filtered.filter((o) => !o.isRelevant).sort((a, b) => a.name.localeCompare(b.name))

  function toggle(id: string) {
    onChange(selectedIds.includes(id) ? selectedIds.filter((s) => s !== id) : [...selectedIds, id])
  }

  if (!studentId || options.length === 0) {
    return null
  }

  return (
    <div className="space-y-2">
      <input
        type="search"
        value={search}
        onChange={(e) => setSearch(e.target.value)}
        placeholder="Søg personale…"
        className="w-full px-3 py-1.5 border border-gray-300 rounded-lg text-sm focus:outline-hidden focus:ring-2 focus:ring-brand-500"
      />
      <div className="max-h-48 overflow-y-auto border border-gray-200 rounded-lg divide-y divide-gray-100">
        {relevant.length > 0 && (
          <div>
            <p className="px-3 py-1.5 text-xs font-semibold text-gray-500 bg-gray-50">
              Klassens personale
            </p>
            {relevant.map((o) => (
              <label
                key={o.id}
                className="flex items-center gap-3 px-3 py-2.5 hover:bg-gray-50 cursor-pointer"
              >
                <input
                  type="checkbox"
                  checked={selectedIds.includes(o.id)}
                  onChange={() => toggle(o.id)}
                  className="rounded-sm border-gray-300 text-brand-600 focus:ring-brand-500 h-4 w-4 shrink-0"
                />
                <span className="text-sm text-gray-900">{o.name}</span>
              </label>
            ))}
          </div>
        )}
        {rest.length > 0 && (
          <div>
            <p className="px-3 py-1.5 text-xs font-semibold text-gray-500 bg-gray-50">Øvrige</p>
            {rest.map((o) => (
              <label
                key={o.id}
                className="flex items-center gap-3 px-3 py-2.5 hover:bg-gray-50 cursor-pointer"
              >
                <input
                  type="checkbox"
                  checked={selectedIds.includes(o.id)}
                  onChange={() => toggle(o.id)}
                  className="rounded-sm border-gray-300 text-brand-600 focus:ring-brand-500 h-4 w-4 shrink-0"
                />
                <span className="text-sm text-gray-900">{o.name}</span>
              </label>
            ))}
          </div>
        )}
        {filtered.length === 0 && (
          <p className="px-3 py-3 text-sm text-gray-400">Ingen resultater</p>
        )}
      </div>
    </div>
  )
}

interface NotifyStaffToggleProps {
  studentId: string
  selectedIds: string[]
  onChange: (ids: string[]) => void
}

/** Optional recipient picker; when nobody is picked the API notifies the class's staff. */
function NotifyStaffToggle({ studentId, selectedIds, onChange }: NotifyStaffToggleProps) {
  return (
    <details className="group text-left">
      <summary className="inline-flex items-center gap-2 px-3 py-1.5 rounded-lg border border-gray-300 bg-white text-sm text-gray-700 hover:border-brand-400 hover:text-brand-700 cursor-pointer select-none list-none [&::-webkit-details-marker]:hidden">
        <svg
          width="16"
          height="16"
          viewBox="0 0 24 24"
          fill="none"
          stroke="currentColor"
          strokeWidth="2"
          strokeLinecap="round"
          strokeLinejoin="round"
          className="shrink-0"
        >
          <path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2" />
          <circle cx="9" cy="7" r="4" />
          <path d="M23 21v-2a4 4 0 0 0-3-3.87" />
          <path d="M16 3.13a4 4 0 0 1 0 7.75" />
        </svg>
        {selectedIds.length > 0
          ? `${selectedIds.length} ${selectedIds.length === 1 ? 'modtager' : 'modtagere'} valgt`
          : 'Vælg modtagere'}
        <svg
          width="14"
          height="14"
          viewBox="0 0 24 24"
          fill="none"
          stroke="currentColor"
          strokeWidth="2"
          strokeLinecap="round"
          strokeLinejoin="round"
          className="shrink-0 transition-transform group-open:rotate-180"
        >
          <polyline points="6 9 12 15 18 9" />
        </svg>
      </summary>
      <div className="mt-2 space-y-2">
        <p className="text-xs text-gray-500">
          Valgfrit. Vælger du ingen, får klassens lærere og pædagoger besked.
        </p>
        <NotifyStaffPicker studentId={studentId} selectedIds={selectedIds} onChange={onChange} />
      </div>
    </details>
  )
}

export default function ParentContactBookPage() {
  usePageTitle('Kontaktbog')
  const qc = useQueryClient()
  const [pickedStudentId, setPickedStudentId] = useState<string | null>(null)
  const [messageBody, setMessageBody] = useState('')
  const [replyNotifyStaffIds, setReplyNotifyStaffIds] = useState<string[]>([])
  const [newMessageBody, setNewMessageBody] = useState('')
  const [newNotifyStaffIds, setNewNotifyStaffIds] = useState<string[]>([])
  const [showMobileMessages, setShowMobileMessages] = useState(false)
  const messagesEndRef = useRef<HTMLDivElement>(null)

  const threadsQueryKey = [{ _id: 'getApiV1ContactThreads' }] as const

  const { data: threads = [], isLoading: threadsLoading } = useQuery({
    queryKey: threadsQueryKey,
    queryFn: async () => {
      const { data } = await getApiV1ContactThreads({ throwOnError: false })
      return (data ?? []) as ContactThreadDto[]
    },
  })

  const { data: parentMe } = useQuery({
    queryKey: [{ _id: 'getApiV1ParentsMe' }],
    queryFn: async () => {
      const { data } = await getApiV1ParentsMe({ throwOnError: false })
      return data
    },
  })

  const students = (parentMe?.students ?? []) as ParentStudentDto[]
  const validStudents = students.filter(
    (s): s is { studentId: string; studentName?: string | null } => !!s.studentId
  )

  // One conversation per child: every child gets a row, with its thread if one exists.
  const rows = [
    ...validStudents.map((s) => ({
      studentId: s.studentId,
      studentName: s.studentName ?? '',
      thread: threads.find((t) => t.studentId === s.studentId),
    })),
    ...threads
      .filter((t) => !validStudents.some((s) => s.studentId === t.studentId))
      .map((t) => ({ studentId: t.studentId, studentName: t.studentName, thread: t })),
  ]
  // With one child there is nothing to choose, so open it straight away.
  const selectedStudentId = pickedStudentId ?? (rows.length === 1 ? rows[0].studentId : null)
  const selectedRow = rows.find((r) => r.studentId === selectedStudentId)
  const selectedThread = selectedRow?.thread
  const selectedThreadId = selectedThread?.id ?? null

  const { data: messagesData } = useQuery({
    queryKey: [
      { _id: 'getApiV1ContactThreadsByThreadIdMessages', path: { threadId: selectedThreadId } },
    ],
    queryFn: async () => {
      const { data } = await getApiV1ContactThreadsByThreadIdMessages({
        path: { threadId: selectedThreadId! },
        query: { page: 1, pageSize: 50 },
        throwOnError: false,
      })
      return (data ?? {
        items: [],
        total: 0,
        page: 1,
        pageSize: 50,
      }) as PagedResult<ContactMessageDto>
    },
    enabled: selectedThreadId !== null,
  })

  const messages = messagesData?.items ?? []

  const readMutation = useMutation({
    mutationFn: async (threadId: string) => {
      await postApiV1ContactThreadsByThreadIdRead({ path: { threadId }, throwOnError: false })
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: threadsQueryKey })
    },
  })

  const sendMessageMutation = useMutation({
    mutationFn: async ({
      threadId,
      body,
      notifyStaffIds,
    }: {
      threadId: string
      body: string
      notifyStaffIds: string[]
    }) => {
      await postApiV1ContactThreadsByThreadIdMessages({
        path: { threadId },
        body: { body, notifyStaffIds },
        throwOnError: true,
      })
    },
    onSuccess: () => {
      qc.invalidateQueries({
        queryKey: [
          { _id: 'getApiV1ContactThreadsByThreadIdMessages', path: { threadId: selectedThreadId } },
        ],
      })
      qc.invalidateQueries({ queryKey: threadsQueryKey })
      setMessageBody('')
      setReplyNotifyStaffIds([])
    },
  })

  const createThreadMutation = useMutation({
    mutationFn: async ({
      studentId,
      body,
      notifyStaffIds,
    }: {
      studentId: string
      body: string
      notifyStaffIds: string[]
    }) => {
      const { data } = await postApiV1ContactThreads({
        body: { studentId, body, notifyStaffIds },
        throwOnError: true,
      })
      return data
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: threadsQueryKey })
      setNewMessageBody('')
      setNewNotifyStaffIds([])
      setShowMobileMessages(true)
    },
  })

  function handleSelectStudent(studentId: string, threadId: string | undefined) {
    setPickedStudentId(studentId)
    setShowMobileMessages(true)
    setReplyNotifyStaffIds([])
    setNewNotifyStaffIds([])
    if (threadId) {
      readMutation.mutate(threadId)
    }
  }

  function handleSend() {
    if (!selectedThreadId || !messageBody.trim()) {
      return
    }
    sendMessageMutation.mutate({
      threadId: selectedThreadId,
      body: messageBody.trim(),
      notifyStaffIds: replyNotifyStaffIds,
    })
  }

  function handleStartNewThread() {
    if (!selectedStudentId || !newMessageBody.trim()) {
      return
    }
    createThreadMutation.mutate({
      studentId: selectedStudentId,
      body: newMessageBody.trim(),
      notifyStaffIds: newNotifyStaffIds,
    })
  }

  useEffect(() => {
    messagesEndRef.current?.scrollIntoView({ behavior: 'smooth' })
  }, [messages.length])

  return (
    <div className="h-full min-h-0 lg:p-6 bg-gray-50">
      <div className="flex h-full min-h-0 overflow-hidden bg-white lg:rounded-xl lg:border lg:border-gray-200 lg:shadow-sm">
        {/* Children list — hidden on mobile when the message panel is open */}
        <div
          className={`w-full lg:w-96 xl:w-[26rem] shrink-0 border-r border-gray-200 bg-white flex flex-col ${showMobileMessages ? 'hidden lg:flex' : 'flex'}`}
        >
          <div className="px-5 py-5 border-b border-gray-100">
            <h1 className="font-display text-2xl font-semibold text-gray-900">Kontaktbog</h1>
            <p className="mt-1 text-sm text-gray-500">Én samtale med skolen pr. barn</p>
          </div>

          {threadsLoading && (
            <div className="flex-1 flex items-center justify-center text-sm text-gray-500">
              Indlæser…
            </div>
          )}

          <div className="flex-1 overflow-y-auto divide-y divide-gray-100">
            {!threadsLoading &&
              rows.map((row) => (
                <button
                  key={row.studentId}
                  data-testid="parent-contact-thread-row"
                  onClick={() => handleSelectStudent(row.studentId, row.thread?.id)}
                  className={`w-full text-left px-5 py-4 hover:bg-gray-50 transition-colors ${selectedStudentId === row.studentId ? 'bg-brand-50' : ''}`}
                >
                  <div className="flex items-center gap-2 mb-1">
                    <span className="flex-1 min-w-0 truncate font-medium text-gray-900">
                      {row.studentName}
                    </span>
                    {row.thread?.lastMessageSentAt && (
                      <span className="shrink-0 text-xs text-gray-400">
                        {formatMessageTime(row.thread.lastMessageSentAt)}
                      </span>
                    )}
                    {(row.thread?.unreadCount ?? 0) > 0 && (
                      <span className="inline-flex items-center justify-center h-5 min-w-5 px-1.5 rounded-full bg-brand-600 text-white text-xs font-semibold">
                        {row.thread?.unreadCount}
                      </span>
                    )}
                  </div>
                  {row.thread?.lastMessageBody ? (
                    <p className="text-sm text-gray-500 truncate">
                      {truncate(row.thread.lastMessageBody, 80)}
                    </p>
                  ) : (
                    <p className="text-sm text-gray-400">Ingen beskeder endnu</p>
                  )}
                </button>
              ))}
          </div>
        </div>

        {/* Message panel */}
        <div
          className={`flex-1 flex flex-col bg-gray-50 min-w-0 ${showMobileMessages ? 'flex' : 'hidden lg:flex'}`}
        >
          {selectedRow ? (
            <>
              {/* Header */}
              <div className="px-5 py-4 bg-white border-b border-gray-200 flex items-center gap-3">
                <button
                  onClick={() => setShowMobileMessages(false)}
                  className="lg:hidden p-1 rounded-sm text-gray-500 hover:text-gray-700"
                  aria-label="Tilbage"
                >
                  <svg
                    width="18"
                    height="18"
                    viewBox="0 0 24 24"
                    fill="none"
                    stroke="currentColor"
                    strokeWidth="2"
                    strokeLinecap="round"
                    strokeLinejoin="round"
                  >
                    <polyline points="15 18 9 12 15 6" />
                  </svg>
                </button>
                <div className="min-w-0">
                  <p className="font-semibold text-gray-900 truncate">{selectedRow.studentName}</p>
                  <p className="text-sm text-gray-500">Samtale med skolen</p>
                </div>
              </div>

              {selectedThread ? (
                <>
                  {/* Messages */}
                  <div
                    data-testid="parent-contact-conversation"
                    className="flex-1 overflow-y-auto px-5 py-5 space-y-4"
                  >
                    {messages.map((msg) => {
                      const isOwn = msg.senderType === 'Parent'
                      return (
                        <div
                          key={msg.id}
                          className={`flex flex-col ${isOwn ? 'items-end' : 'items-start'}`}
                        >
                          <div
                            className={`max-w-[85%] lg:max-w-2xl px-4 py-2.5 rounded-xl text-sm lg:text-base ${isOwn ? 'bg-blue-100 text-gray-900' : 'bg-white border border-gray-200 text-gray-900'}`}
                          >
                            {!isOwn && (
                              <p className="text-xs lg:text-sm font-medium text-gray-600 mb-1">
                                {msg.senderName}
                              </p>
                            )}
                            <p className="whitespace-pre-wrap">{msg.body}</p>
                          </div>
                          <p className="text-xs text-gray-400 mt-1 px-1">
                            {formatMessageTime(msg.sentAt)}
                          </p>
                        </div>
                      )
                    })}
                    <div ref={messagesEndRef} />
                  </div>

                  {/* Input */}
                  <div className="px-5 py-4 bg-white border-t border-gray-200 space-y-3">
                    <NotifyStaffToggle
                      studentId={selectedThread.studentId}
                      selectedIds={replyNotifyStaffIds}
                      onChange={setReplyNotifyStaffIds}
                    />
                    <div className="flex gap-2 items-end">
                      <textarea
                        value={messageBody}
                        onChange={(e) => setMessageBody(e.target.value)}
                        rows={3}
                        placeholder="Skriv en besked…"
                        data-testid="parent-contact-composer"
                        className="flex-1 px-3 py-2 border border-gray-300 rounded-lg text-sm lg:text-base focus:outline-hidden focus:ring-2 focus:ring-brand-500 resize-none"
                        onKeyDown={(e) => {
                          if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
                            e.preventDefault()
                            handleSend()
                          }
                        }}
                      />
                      <button
                        onClick={handleSend}
                        data-testid="parent-contact-send"
                        disabled={sendMessageMutation.isPending || !messageBody.trim()}
                        className="px-5 py-2.5 bg-brand-600 text-white text-sm font-medium rounded-lg hover:bg-brand-700 transition-colors disabled:opacity-50 shrink-0"
                      >
                        {sendMessageMutation.isPending ? 'Sender…' : 'Send'}
                      </button>
                    </div>
                    {sendMessageMutation.isError && (
                      <p className="text-xs text-red-600">Der opstod en fejl. Prøv igen.</p>
                    )}
                  </div>
                </>
              ) : (
                /* First message about this child */
                <div className="flex-1 flex flex-col items-center justify-center px-6 py-8">
                  <div className="w-full max-w-xl space-y-3">
                    <p className="text-gray-700">
                      Skriv den første besked om {selectedRow.studentName}.
                    </p>
                    <textarea
                      value={newMessageBody}
                      onChange={(e) => setNewMessageBody(e.target.value)}
                      rows={5}
                      placeholder="Skriv din besked til skolen…"
                      data-testid="parent-contact-new-body"
                      className="w-full px-3 py-2 border border-gray-300 rounded-lg text-sm lg:text-base focus:outline-hidden focus:ring-2 focus:ring-brand-500 resize-none"
                    />
                    <NotifyStaffToggle
                      studentId={selectedRow.studentId}
                      selectedIds={newNotifyStaffIds}
                      onChange={setNewNotifyStaffIds}
                    />
                    <button
                      onClick={handleStartNewThread}
                      data-testid="parent-contact-start"
                      disabled={createThreadMutation.isPending || !newMessageBody.trim()}
                      className="w-full px-4 py-2.5 bg-brand-600 text-white text-sm font-medium rounded-lg hover:bg-brand-700 transition-colors disabled:opacity-50"
                    >
                      {createThreadMutation.isPending ? 'Sender…' : 'Send'}
                    </button>
                    {createThreadMutation.isError && (
                      <p className="text-xs text-red-600">Der opstod en fejl. Prøv igen.</p>
                    )}
                  </div>
                </div>
              )}
            </>
          ) : (
            <div className="flex-1 flex flex-col items-center justify-center gap-3 px-8 text-center">
              <p className="font-medium text-gray-900">Vælg et barn</p>
              <p className="max-w-xs text-sm text-gray-500">
                Klik på dit barn til venstre for at skrive til skolen.
              </p>
            </div>
          )}
        </div>
      </div>
    </div>
  )
}
