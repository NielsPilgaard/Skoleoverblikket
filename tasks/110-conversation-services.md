---
title: 'Beskeder, klassechat and kontaktbog get owning services'
purpose: 'Stop group messages from being emailed twice, then move the three conversation features out of their controllers.'
description: >-
  A group message is emailed directly and again as a notification, and the direct
  email ignores the recipient's settings. Fix that first. Then give Beskeder,
  klassechat and kontaktbog one service each, with one shared lookup of who is
  calling.
status: 'Ready'
---

# Beskeder, klassechat and kontaktbog get owning services

## TL;DR

- Found in the 2026-12-26 architecture review. Phase 0 is a small fix every parent would notice. It was found by reading the code, so confirm it with a failing test first.
- Phases 1 and 2 follow the AGENTS.md "Encapsulation" section. Each phase is its own PR.
- Size: Phase 0 S, total M–L. Owner: Agent.

## Phase 0: One email per group message (S)

`SendGroupMessage` in [MessagesController.cs](../api/Skoleoverblikket.Api/Controllers/MessagesController.cs) sends the message to everyone in Bcc, then calls `CreateBatchAsync` with `NotificationType.GroupMessage`, which queues an email too, since that type has email on by default. The direct email doesn't check notification settings, although its footer says the person has email notifications turned on.

- [ ] Test first: one group message gives each recipient one email, and none if they turned email off for group messages.
- [ ] Send only through the notification path and its queue, so a slow mail server doesn't hold up the request.
- [ ] Keep the full message text in the email. The notification email only has a title today, so let a `NotificationRequest` carry its own email content.
- [ ] A failed notification doesn't fail the request after the message is saved, as in klassechat and kontaktbog. That covers single messages too.

## Phase 1: One lookup of who is calling (S)

25 queries in 8 controllers find a parent or staff member from the login. Beskeder and klassechat have a `ResolveCallerAsync` each, and kontaktbog repeats it inline.

- [ ] One service returns the caller as parent or staff (id, name, admin), and names for a mixed list of senders.
- [ ] Use it in the three conversation controllers and `NotificationsController`. Move other controllers when their logic next changes.
- [ ] `SenderType` and `RecipientType` describe the same thing. Merge them only if it needs no migration.

## Phase 2: One service per feature (M)

- [ ] `MessageService`, `ClassChatService` and an extended `ContactThreadService` own their entities. The controllers stop injecting `AppDbContext`.
- [ ] The rules move along: who may write to whom, who may reply, who may delete a post, who gets notified.
- [ ] Sending a message checks that the recipient exists. Today only parent-to-parent messages look the recipient up.
- [ ] The inbox and sent lists return threads from the server. [MessagesPage.tsx](../web/src/pages/MessagesPage.tsx) builds them itself from the latest 50 received and 50 sent, so long threads can split. Remove `buildThreadRoots` and the hand-written DTO types.
- [ ] Tests create messages through the services.
- [ ] Attachments in klassechat move to the shared upload in [112](112-one-upload-path-with-chat.md).

## Done when

The three controllers only bind, authorize, call and map, and `/verify` and `/test` pass.
