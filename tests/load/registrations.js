import http from "k6/http";
import { check, sleep } from "k6";

const baseUrl = __ENV.BASE_URL || "http://localhost:8080";

export const options = {
  stages: [
    { duration: "20s", target: 50 },
    { duration: "30s", target: 200 },
    { duration: "15s", target: 0 },
  ],
  thresholds: {
    http_req_failed: ["rate<0.05"],
    http_req_duration: ["p(95)<1500"],
  },
};

export default function () {
  const joined = http.post(`${baseUrl}/api/waiting-room`);
  if (!check(joined, { "waiting room returns 202": (r) => r.status === 202 })) return;

  const ticket = joined.json("ticket");
  let admitted = false;
  for (let attempt = 0; attempt < 90; attempt++) {
    const state = http.get(`${baseUrl}/api/waiting-room/${ticket}`);
    if (state.status === 200 && state.json("admitted")) {
      admitted = true;
      break;
    }
    sleep(1);
  }
  if (!admitted) {
    check(null, { "admitted before timeout": () => false });
    return;
  }

  const response = http.post(
    `${baseUrl}/api/registrations`,
    JSON.stringify({
      fullName: `Load User ${__VU}`,
      email: `load-${__VU}-${__ITER}@example.test`,
      eventId: __ENV.EVENT_ID || "k6-load-test",
    }),
    {
      headers: {
        "Content-Type": "application/json",
        "X-Waiting-Room-Ticket": ticket,
      },
    },
  );
  check(response, { "registration accepted": (r) => r.status === 202 });
}
