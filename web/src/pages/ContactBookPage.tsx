import { useState, useEffect, useRef } from 'react'
import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query'
import { usePageTitle } from '../hooks/usePageTitle'
import { formatMessageTime, truncate } from '../lib/messageFormat'
import {
  getApiV1ContactThreads,
  getApiV1ContactThreadsByThreadIdMessages,
  getApiV1Students,
  postApiV1ContactThreads,
  postApiV1ContactThreadsByThreadIdRead,
  postApiV1ContactThreadsByThreadIdMessages,
} from '../api/generated/sdk.gen'
import { Select } from '../components/ui/select'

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

export default function ContactBookPage() {
  usePageTitle('Kontaktbog')
  const qc = useQueryClient()
  const [selectedThreadId, setSelectedThreadId] = useState<string | null>(null)
  const [messageBody, setMessageBody] = useState('')
  const [showMobileMessages, setShowMobileMessages] = useState(false)
  const [showCompose, setShowCompose] = useState(false)
  const [composeStudentId, setComposeStudentId] = useState<string>('')
  const [composeBody, setComposeBody] = useState('')
  const messagesEndRef = useRef<HTMLDivElement>(null)

  const threadsQueryKey = [{ _id: 'getApiV1ContactThreads' }] as const

  const { data: threads = [], isLoading: threadsLoading } = useQuery({
    queryKey: threadsQueryKey,
    queryFn: async () => {
      const { data } = await getApiV1ContactThreads({ throwOnError: false })
      return (data ?? []) as ContactThreadDto[]
    },
  })

  const {
    data: students = [],
    isLoading: studentsLoading,
    error: studentsError,
  } = useQuery({
    queryKey: [{ _id: 'getApiV1Students' }],
    queryFn: async () => {
      const { data } = await getApiV1Students({ throwOnError: false })
      return (data ?? []) as { id: string; name: string | null; className: string | null }[]
    },
    enabled: showCompose,
  })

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
    mutationFn: async ({ threadId, body }: { threadId: string; body: string }) => {
      await postApiV1ContactThreadsByThreadIdMessages({
        path: { threadId },
        body: { body },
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
    },
  })

  const newThreadMutation = useMutation({
    mutationFn: async ({ studentId, body }: { studentId: string; body: string }) => {
      const { data } = await postApiV1ContactThreads({
        body: { studentId, body },
        throwOnError: true,
      })
      return data as { id: string } | null
    },
    onSuccess: (data) => {
      qc.invalidateQueries({ queryKey: threadsQueryKey })
      if (data?.id) {
        setSelectedThreadId(data.id)
        setShowMobileMessages(true)
      }
      setShowCompose(false)
      setComposeStudentId('')
      setComposeBody('')
    },
  })

  function handleSelectThread(threadId: string) {
    setSelectedThreadId(threadId)
    setShowMobileMessages(true)
    readMutation.mutate(threadId)
  }

  function handleSend() {
    if (!selectedThreadId || !messageBody.trim()) {
      return
    }
    sendMessageMutation.mutate({ threadId: selectedThreadId, body: messageBody.trim() })
  }

  // One conversation per child: picking a student who already has one opens it instead.
  function handleComposeStudent(studentId: string) {
    const existing = threads.find((t) => t.studentId === studentId)
    if (existing) {
      setShowCompose(false)
      setComposeStudentId('')
      handleSelectThread(existing.id)
      return
    }
    setComposeStudentId(studentId)
  }

  function handleNewThread() {
    if (!composeStudentId || !composeBody.trim()) {
      return
    }
    newThreadMutation.mutate({ studentId: composeStudentId, body: composeBody.trim() })
  }

  useEffect(() => {
    messagesEndRef.current?.scrollIntoView({ behavior: 'smooth' })
  }, [messages.length])

  const selectedThread = threads.find((t) => t.id === selectedThreadId)

  return (
    <div className="h-full min-h-0 lg:p-6 bg-gray-50">
      <div className="flex h-full min-h-0 overflow-hidden bg-white lg:rounded-xl lg:border lg:border-gray-200 lg:shadow-sm">
        {/* Thread list — hidden on mobile when message panel is open */}
        <div
          className={`w-full lg:w-96 xl:w-[26rem] shrink-0 border-r border-gray-200 bg-white flex flex-col ${showMobileMessages ? 'hidden lg:flex' : 'flex'}`}
        >
          <div className="px-4 py-4 border-b border-gray-100 space-y-3">
            <h1 className="font-display text-xl font-semibold text-gray-900">
              Kontaktbog – alle klasser
            </h1>
            <button
              onClick={() => setShowCompose(true)}
              className="w-full flex items-center justify-center gap-1.5 px-3 py-2 rounded-lg bg-brand-600 text-white text-sm font-medium hover:bg-brand-700 transition-colors"
            >
              <svg
                className="shrink-0"
                width="16"
                height="16"
                viewBox="0 0 24 24"
                fill="none"
                stroke="currentColor"
                strokeWidth="2"
                strokeLinecap="round"
                strokeLinejoin="round"
              >
                <line x1="12" y1="5" x2="12" y2="19" />
                <line x1="5" y1="12" x2="19" y2="12" />
              </svg>
              Ny samtale
            </button>
          </div>

          {/* New thread compose panel */}
          {showCompose && (
            <div className="border-b border-gray-200 bg-gray-50 px-4 py-3 space-y-2">
              <p className="text-xs font-medium text-gray-700">Ny samtale</p>
              <Select
                label="Elev"
                hideLabel
                options={[
                  { value: '', label: 'Vælg elev…' },
                  ...students.map((s) => ({
                    value: s.id,
                    label: `${s.name ?? 'Ukendt elev'}${s.className ? ` (${s.className})` : ''}${threads.some((t) => t.studentId === s.id) ? ' – har en samtale' : ''}`,
                  })),
                ]}
                value={composeStudentId}
                onChange={handleComposeStudent}
              />
              {students.length === 0 && !studentsLoading && studentsError && (
                <p className="text-xs text-red-600">Kunne ikke indlæse elever. Prøv igen.</p>
              )}
              <textarea
                value={composeBody}
                onChange={(e) => setComposeBody(e.target.value)}
                rows={3}
                placeholder="Skriv din første besked…"
                className="w-full px-3 py-2 border border-gray-300 rounded-lg text-sm focus:outline-hidden focus:ring-2 focus:ring-brand-500 resize-none"
                onKeyDown={(e) => {
                  if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
                    e.preventDefault()
                    handleNewThread()
                  }
                }}
              />
              {newThreadMutation.isError && (
                <p className="text-xs text-red-600">Der opstod en fejl. Prøv igen.</p>
              )}
              <div className="flex gap-2 justify-end">
                <button
                  onClick={() => {
                    setShowCompose(false)
                    setComposeStudentId('')
                    setComposeBody('')
                  }}
                  className="px-3 py-1.5 text-xs text-gray-600 hover:text-gray-800 transition-colors"
                >
                  Annuller
                </button>
                <button
                  onClick={handleNewThread}
                  disabled={newThreadMutation.isPending || !composeStudentId || !composeBody.trim()}
                  className="px-3 py-1.5 bg-brand-600 text-white text-xs font-medium rounded-lg hover:bg-brand-700 transition-colors disabled:opacity-50"
                >
                  {newThreadMutation.isPending ? 'Sender…' : 'Send'}
                </button>
              </div>
            </div>
          )}

          {threadsLoading && (
            <div className="flex-1 flex items-center justify-center text-sm text-gray-500">
              Indlæser…
            </div>
          )}

          {!threadsLoading && threads.length === 0 && (
            <div className="flex-1 flex items-center justify-center px-4">
              <p className="text-sm text-gray-500 text-center">Ingen beskeder endnu</p>
            </div>
          )}

          <div className="flex-1 overflow-y-auto divide-y divide-gray-100">
            {threads.map((thread) => (
              <button
                key={thread.id}
                data-testid="contact-thread-row"
                onClick={() => handleSelectThread(thread.id)}
                className={`w-full text-left px-4 lg:px-5 py-3 lg:py-4 hover:bg-gray-50 transition-colors ${selectedThreadId === thread.id ? 'bg-brand-50' : ''}`}
              >
                <div className="flex items-center gap-2 mb-0.5">
                  <span className="flex-1 min-w-0 truncate font-medium text-sm lg:text-base text-gray-900">
                    {thread.studentName}
                  </span>
                  {thread.lastMessageSentAt && (
                    <span className="shrink-0 text-xs text-gray-400">
                      {formatMessageTime(thread.lastMessageSentAt)}
                    </span>
                  )}
                  {thread.unreadCount > 0 && (
                    <span
                      data-testid="contact-thread-unread"
                      className="inline-flex items-center justify-center h-5 min-w-5 px-1.5 rounded-full bg-brand-600 text-white text-xs font-semibold"
                    >
                      {thread.unreadCount}
                    </span>
                  )}
                </div>
                {thread.lastMessageBody && (
                  <p className="text-xs lg:text-sm text-gray-500 truncate">
                    {truncate(thread.lastMessageBody, 80)}
                  </p>
                )}
              </button>
            ))}
          </div>
        </div>

        {/* Message panel */}
        <div
          className={`flex-1 flex flex-col bg-gray-50 min-w-0 ${showMobileMessages ? 'flex' : 'hidden lg:flex'}`}
        >
          {selectedThread ? (
            <>
              {/* Header */}
              <div className="px-4 py-3 bg-white border-b border-gray-200 flex items-center gap-3">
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
                <div>
                  <p className="font-semibold text-sm lg:text-base text-gray-900">
                    {selectedThread.studentName}
                  </p>
                  <p className="text-xs lg:text-sm text-gray-500">Samtale med forældre</p>
                </div>
              </div>

              {/* Messages */}
              <div
                data-testid="contact-conversation"
                className="flex-1 overflow-y-auto px-4 py-4 space-y-3"
              >
                {messages.map((msg) => {
                  const isOwn = msg.senderType === 'Staff'
                  return (
                    <div
                      key={msg.id}
                      className={`flex flex-col ${isOwn ? 'items-end' : 'items-start'}`}
                    >
                      <div
                        className={`max-w-[85%] lg:max-w-2xl px-3 lg:px-4 py-2 lg:py-2.5 rounded-xl text-sm lg:text-base ${isOwn ? 'bg-blue-100 text-gray-900' : 'bg-white border border-gray-200 text-gray-900'}`}
                      >
                        {!isOwn && (
                          <p className="text-xs font-medium text-gray-600 mb-1">{msg.senderName}</p>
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
              <div className="px-4 py-3 bg-white border-t border-gray-200">
                <div className="flex gap-2 items-end">
                  <textarea
                    value={messageBody}
                    onChange={(e) => setMessageBody(e.target.value)}
                    rows={3}
                    placeholder="Skriv en besked…"
                    data-testid="contact-composer"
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
                    data-testid="contact-send"
                    disabled={sendMessageMutation.isPending || !messageBody.trim()}
                    className="px-4 py-2 bg-brand-600 text-white text-sm font-medium rounded-lg hover:bg-brand-700 transition-colors disabled:opacity-50 shrink-0"
                  >
                    {sendMessageMutation.isPending ? 'Sender…' : 'Send'}
                  </button>
                </div>
                {sendMessageMutation.isError && (
                  <p className="text-xs text-red-600 mt-1">Der opstod en fejl. Prøv igen.</p>
                )}
              </div>
            </>
          ) : (
            <div className="flex-1 flex flex-col items-center justify-center gap-3 px-8 text-center">
              <div className="flex items-center justify-center w-12 h-12 rounded-full bg-brand-50 text-brand-600">
                <svg
                  width="24"
                  height="24"
                  viewBox="0 0 24 24"
                  fill="none"
                  stroke="currentColor"
                  strokeWidth="2"
                  strokeLinecap="round"
                  strokeLinejoin="round"
                >
                  <path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z" />
                </svg>
              </div>
              <p className="font-medium text-gray-900">Vælg en samtale</p>
              <p className="max-w-xs text-sm text-gray-500">
                Klik på en elev til venstre for at læse og svare forældrene. Vil du skrive først, så
                tryk på »Ny samtale«.
              </p>
            </div>
          )}
        </div>
      </div>
    </div>
  )
}
