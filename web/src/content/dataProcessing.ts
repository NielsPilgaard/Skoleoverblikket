/**
 * Databehandleraftale version and sub-processor list, shared by the public pages, the privacy
 * policy and the admin banner.
 *
 * DPA_VERSION must match DataProcessingAgreementService.CurrentVersion in the API. Bump both when
 * the agreement text changes; every school is then asked to accept again. The version also covers the
 * handelsbetingelser, which are accepted together with it. Publish the replaced version of both under
 * their own addresses first, like site/src/pages/databehandleraftale-1-2.astro.
 *
 * Changing SUB_PROCESSORS: send the 30-day notice from the backoffice first, then update the list
 * on the date given in the notice.
 */
export const DPA_VERSION = '1.3'
export const DPA_UPDATED = 'december 2026'

/** Days of notice schools get before a new sub-processor is used. */
export const SUB_PROCESSOR_NOTICE_DAYS = 30

/** Days a school has to object after a sub-processor notice. */
export const SUB_PROCESSOR_OBJECTION_DAYS = 14

/** Days a school's data is kept after the subscription is canceled. Matches the API. */
export const RETENTION_DAYS_AFTER_CANCELLATION = 90

/** Days backups of the database and uploaded files are kept before they are deleted. */
export const BACKUP_RETENTION_DAYS = 14

/** Days server logs and traces are kept at Grafana Labs. An upper bound: a cheaper plan keeps them shorter. */
export const LOG_RETENTION_DAYS = 30

/** Days error reports are kept at elmah.io. An upper bound: a cheaper plan keeps them shorter. */
export const ERROR_LOG_RETENTION_DAYS = 90

/** Days Keycloak keeps login events. Matches eventsExpiration in the realm file. */
export const LOGIN_EVENT_RETENTION_DAYS = 90

/** Days backups of Kupro, our issue tracker, are kept. Feedback reports are stored there. */
export const FEEDBACK_BACKUP_RETENTION_DAYS = 35

/** Price for assistance and audits beyond what the agreement includes. */
export const ASSISTANCE_HOURLY_RATE = '1.000 kr. ekskl. moms (1.250 kr. inkl. moms)'

/** The legal entity behind Skoleoverblikket: data processor in the DPA, controller in the privacy policy. */
export const COMPANY = {
  name: 'Pilgaard Development',
  cvr: '41249269',
  address: 'Nordlyvej 20, 8550 Ryomgård',
}

export interface SubProcessor {
  name: string
  /** Registered address, so the school can identify the legal entity. */
  address: string
  purpose: string
  data: string
  location: string
  /** Legal basis for transfers out of the EU/EEA (GDPR chapter V). */
  transfer: string
}

const NO_TRANSFER = 'Ingen overførsel ud af EU/EØS'

/**
 * Processors of the schools' data. Only what runs today: a new purpose or processor is added when it
 * ships, with the notice. Not here:
 * - Stripe only gets our own customer data (the school as a paying customer), where we are the
 *   controller. See the privacy policy.
 * - Kupro (feedback reports) is run by the same company, on OVHcloud.
 * - The uptime and heartbeat services see no personal data and no school names.
 */
export const SUB_PROCESSORS: SubProcessor[] = [
  {
    name: 'OVH SAS (OVHcloud)',
    address: '2 rue Kellermann, 59100 Roubaix, Frankrig',
    purpose:
      'Servere, database, filopbevaring og sikkerhedskopier. Vores e-mailpostkasser, som modtager henvendelser og filer fra skolen, og de fejlmeldinger, brugerne sender fra menuen',
    data: 'Alle data i Skoleoverblikket. Ved henvendelser: afsenderens navn og e-mailadresse, indholdet og vedhæftede filer',
    location: 'EU (Frankrig)',
    transfer: NO_TRANSFER,
  },
  {
    name: 'Scaleway SAS',
    address: "8 rue de la Ville l'Evêque, 75008 Paris, Frankrig",
    purpose:
      'Afsendelse af e-mails (invitationer, notifikationer, beskeder), AI-funktioner (forslag i ugeplanen og skemaimport), hjælp til flytning og nye importformater (pseudonymiserede eksempelfiler) og en ekstra kopi af sikkerhedskopierne',
    data: 'Ved e-mails: modtagerens navn og e-mailadresse samt e-mailens indhold. Ved AI: den tekst eller fil, funktionen bruger, så vidt muligt uden navne på elever og medarbejdere. Scaleway gemmer ikke indholdet efter svaret, medmindre der opstår en fejl hos dem; så kan det gemmes i op til to uger. Ved flytning: eksempelfiler, hvor navne og kontaktoplysninger er erstattet, før filen sendes. Ved sikkerhedskopier: alle data i Skoleoverblikket, krypteret før de sendes, så Scaleway ikke kan læse dem',
    location: 'EU (Frankrig)',
    transfer: NO_TRANSFER,
  },
  {
    name: 'Grafana Labs Inc.',
    address: '165 Broadway, 23rd Floor, New York, NY 10006, USA',
    purpose: 'Driftslogs og målinger, så vi kan holde tjenesten sikker og stabil',
    data: "Tekniske oplysninger om kald til tjenesten, interne id'er og IP-adresser i serverlogs. E-mailadresser, telefon- og CPR-numre fjernes så vidt muligt, før oplysningerne sendes",
    location: 'Storbritannien (London)',
    transfer:
      'EU-Kommissionens tilstrækkelighedsafgørelse for Storbritannien. Kan Grafana Labs i USA få adgang i forbindelse med drift og support, sker det efter EU-Kommissionens standardkontraktbestemmelser',
  },
  {
    name: 'elmah.io ApS',
    address: 'J.M. Knudsens Vej 14, 8670 Låsby, Danmark (CVR 36084499)',
    purpose: 'Fejllogning, så vi kan rette fejl hurtigt',
    data: "Tekniske oplysninger om fejl og interne id'er. E-mailadresser, telefon- og CPR-numre, formulardata, cookies og IP-adresser fjernes så vidt muligt, før en fejl sendes",
    // elmah.io stores all data in Azure West US / East US and does not offer an EU region.
    // ElmahIoScrubber and the JWT name claim (sub) keep personal data out of what is sent.
    location: 'USA (Microsoft Azure)',
    transfer:
      'EU-U.S. Data Privacy Framework, som Microsoft er certificeret under. Falder ordningen bort, se afsnit 7 i databehandleraftalen',
  },
]
