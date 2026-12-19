// Shared k6 helpers: logins from the seed tool, token per VU, tagged requests. Run through scripts/loadtest.ps1.
import { check, sleep } from 'k6';
import { SharedArray } from 'k6/data';
import http from 'k6/http';
import { Counter } from 'k6/metrics';

const API = __ENV.API_URL || 'http://localhost:5000';
const REALM = __ENV.KEYCLOAK_URL || 'http://localhost:8080/realms/Skoleoverblikket';
const INTENSITY = Number(__ENV.INTENSITY || 1);

// Written by the seed-* Aspire resources (LoadSeed:LoginsDir). One shared password per run.
export const school = new SharedArray('school', () => [
  JSON.parse(open(`./${__ENV.LOGINS_DIR || '.logins'}/${__ENV.SCHOOL || 'storskolen'}.json`)),
])[0];

// Write requests may meet business 4xx (fravær on a weekend, already reported); only 5xx is a failure.
const writeStatuses = http.expectedStatuses({ min: 200, max: 499 });

/** Every 5xx, reads and writes alike. The run passes only with none (task 80). */
export const serverErrors = new Counter('server_errors');

function count5xx(res) {
  if (res.status >= 500) serverErrors.add(1);
}

let session = null;

/** The VU's token for `email`, logging in again when it is about to expire. Null if the login failed. */
export function login(email) {
  if (session?.email === email && session.expires > Date.now() + 30_000) {
    return session.token;
  }

  const res = http.post(
    `${REALM}/protocol/openid-connect/token`,
    {
      grant_type: 'password',
      client_id: 'skoleoverblikket-web',
      username: email,
      password: school.password,
      scope: 'openid',
    },
    { tags: { name: 'login', kind: 'login' } },
  );
  count5xx(res);
  if (!check(res, { 'status 2xx': (r) => r.status === 200 }, { name: 'login' })) {
    session = null;
    return null;
  }
  const body = res.json();
  session = {
    email,
    token: body.access_token,
    expires: Date.now() + body.expires_in * 1000,
  };
  return session.token;
}

function params(token, name, kind, extra = {}) {
  return {
    headers: {
      Authorization: `Bearer ${token}`,
      'Content-Type': 'application/json',
    },
    tags: { name, kind },
    ...extra,
  };
}

/** GET tagged with a readable endpoint name, so Grafana shows one line per screen call. */
export function get(token, path, name) {
  const res = http.get(`${API}${path}`, params(token, name, 'read'));
  count5xx(res);
  check(res, { 'status 2xx': (r) => r.status >= 200 && r.status < 300 }, { name });
  return res;
}

export function post(token, path, body, name) {
  const res = http.post(
    `${API}${path}`,
    JSON.stringify(body),
    params(token, name, 'write', { responseCallback: writeStatuses }),
  );
  count5xx(res);
  check(res, { 'no 5xx': (r) => r.status < 500 }, { name });
  return res;
}

/** Think time between screens. INTENSITY=10 makes every person ten times as busy. */
export function think(minSeconds, maxSeconds) {
  sleep((minSeconds + Math.random() * (maxSeconds - minSeconds)) / INTENSITY);
}

export function pick(list, index) {
  return list[index % list.length];
}

/** Today as yyyy-mm-dd. UTC, because k6 has no time zone data; off only between midnight and 01/02. */
export function today() {
  return new Date().toISOString().slice(0, 10);
}

/** This week's ISO year and week number (UTC). */
export function isoWeek() {
  const d = new Date();
  d.setUTCHours(0, 0, 0, 0);
  d.setUTCDate(d.getUTCDate() + 3 - ((d.getUTCDay() + 6) % 7)); // Thursday of this week
  const year = d.getUTCFullYear();
  const week = Math.ceil(((d - Date.UTC(year, 0, 1)) / 86_400_000 + 1) / 7);
  return { year, week };
}
