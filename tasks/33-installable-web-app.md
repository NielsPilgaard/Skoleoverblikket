---
title: 'Skoleoverblikket som app på telefonen'
purpose: 'Spec for making the web app installable on the home screen with push notifications, without the app stores.'
description: >-
  Adds a web app manifest and a small service worker, so parents and staff can
  put Skoleoverblikket on the home screen and get push notifications there. No
  App Store or Google Play, no offline mode.
status: 'Ready'
---

# Skoleoverblikket som app på telefonen

## TL;DR

- Decided by Niels (2026-12-29): an installable web app, not an app in the stores.
- **Phase 1, install (S)**: manifest, icons and a short guide on Min konto. No blockers.
- **Phase 2, push (M)**: a third channel next to in-app and email. After phase 1.
- Owner: Agent. Phase 2 needs a migration and Niels for the production keys.

## Context

- The app already works on phones ([responsive-ui](../docs/adr/responsive-ui.md)), but has no manifest or service worker. `web/index.html` only has a favicon and an Apple touch icon.
- `NotificationPreference` stores `InApp` and `Email` per person and type. `NotificationService` creates the notifications, and `NotificationEmailQueue` sends the emails.
- On iPhone, web push only works after the page is added to the home screen (iOS 16.4 and newer), so phase 1 comes first.
- `web/nginx.conf` serves files outside `/assets/` with `no-cache`, which is what the manifest and service worker need.

## Phase 1: install

- [ ] `manifest.webmanifest` with name, colours, `display: standalone`, start URL `/`, and icons in 192 and 512 px plus a maskable one.
- [ ] Check login, logout and the silent Keycloak check in standalone mode on a real iPhone and Android phone. The login redirect must come back to the app, not open a browser tab.
- [ ] Standalone mode has no browser back button. Check that every page has a way back, or do [74](74-back-navigation-restores-state.md) first.
- [ ] **Min konto** → **Læg på hjemmeskærmen**: an install button where the browser offers one, otherwise the steps for iPhone. Hidden once installed.
- [ ] Help article and landing page card.

## Phase 2: push

- [ ] `PushSubscription` (login, school, endpoint, keys), owned by a new `PushSubscriptionService`. Delete a subscription on logout, when the push service reports it gone, and when the person or school is deleted.
- [ ] `NotificationPreference.Push`, a third column on the notification settings page, shown only when the device can receive push.
- [ ] Ask for permission only after the person presses **Slå notifikationer til**, never on page load.
- [ ] Send from a queue, as emails are. The text says what kind of news it is ("Ny besked fra skolen") and never names a child or quotes a message, because it shows on a locked screen.
- [ ] A service worker that only handles push and opens the right page on tap. No caching, so a deploy still shows at once.
- [ ] VAPID keys in Dokploy, documented in [DEPLOYMENT.md](../docs/DEPLOYMENT.md).
- [ ] Integration tests: a preference turned off sends nothing, and a subscription never gets another school's notifications.

## Out of scope

- App Store and Google Play.
- Offline mode.

## Decided (Niels, 2026-12-29)

- **Installable web app**, not an app in the stores.
- **Push services don't go on the sub-processor list.** Push messages travel through the phone maker's push service (Apple, Google, Mozilla), with encrypted content. No notice to the schools is needed, so phase 2 isn't blocked.
