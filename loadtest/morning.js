// Scenario 1, morning peak (task 80): staff open their day, parents open the ugeplan and report fravær,
// a few admins watch vikardækning and fravær. Run: pwsh scripts/loadtest.ps1 -Scenario morning
import exec from 'k6/execution';
import { get, login, pick, post, school, think, today } from './lib.js';

const HOLD = __ENV.DURATION || '10m';
const RAMP = __ENV.RAMP || '2m';
// Every staff login, and 30% of parents (the share that opens the app between 07:45 and 08:15).
const staffVUs = school.staff.length;
const parentVUs = Math.round(school.parents.length * 0.3);
const adminVUs = Math.min(3, school.admins.length);

function ramped(fn, target) {
  return {
    executor: 'ramping-vus',
    exec: fn,
    startVUs: 0,
    stages: [
      { duration: RAMP, target },
      { duration: HOLD, target },
      { duration: '30s', target: 0 },
    ],
    gracefulRampDown: '30s',
  };
}

const scenarios = { admin: ramped('admin', adminVUs) };
if (staffVUs > 0) scenarios.staff = ramped('staff', staffVUs);
if (parentVUs > 0) scenarios.parents = ramped('parents', parentVUs);

export const options = {
  scenarios,
  // No url tag: one series per named endpoint, not per GUID (keeps Grafana series few).
  systemTags: ['status', 'method', 'name', 'scenario', 'expected_response', 'check'],
  thresholds: {
    'http_req_duration{kind:read}': ['p(95)<300'],
    'http_req_duration{kind:write}': ['p(95)<500'],
    http_req_failed: ['rate<0.001'],
    checks: ['rate>0.999'],
  },
};

// Per VU: who it is, looked up once.
let me = null;

export function staff() {
  const token = login(pick(school.staff, exec.vu.idInTest));
  me ??= get(token, '/api/v1/staff/me', 'staff me').json();
  get(token, '/api/v1/me', 'me');
  get(token, '/api/v1/stats/my-dashboard', 'my dashboard');
  get(token, `/api/v1/staff/${me.id}/schedule`, 'staff schedule');
  get(token, '/api/v1/substitutions/mine', 'my substitutions');
  get(token, '/api/v1/messages/inbox', 'inbox');
  think(60, 180);
}

export function parents() {
  const token = login(pick(school.parents, exec.vu.idInTest));
  me ??= get(token, '/api/v1/parents/me', 'parent me').json();
  const child = pick(me.students, exec.vu.iterationInScenario);
  get(token, '/api/v1/me', 'me');
  get(token, `/api/v1/classes/${child.classId}/week-plan`, 'ugeplan');
  get(token, `/api/v1/classes/${child.classId}/schedule`, 'class schedule');
  get(token, '/api/v1/messages/inbox', 'inbox');
  get(token, '/api/v1/absence/mine', 'my fravær');
  if (Math.random() < 0.05) {
    post(
      token,
      '/api/v1/absence',
      { studentId: child.studentId, date: today(), endDate: null, category: 'Illness', reason: 'Syg' },
      'report fravær',
    );
  }
  think(120, 300);
}

export function admin() {
  const token = login(pick(school.admins, exec.vu.idInTest));
  const day = today();
  get(token, '/api/v1/me', 'me');
  get(token, '/api/v1/stats/dashboard', 'admin dashboard');
  get(token, '/api/v1/staff-absences', 'vikardækning');
  get(token, `/api/v1/absence?from=${day}&to=${day}`, 'fravær today');
  get(token, '/api/v1/absence/leave-requests', 'leave requests');
  think(20, 60);
}
