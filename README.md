

[![CI](https://github.com/Kubex212/MafiaOnline/actions/workflows/ci.yml/badge.svg)](https://github.com/Kubex212/MafiaOnline/actions/workflows/ci.yml)
[![Live demo](https://img.shields.io/badge/demo-live-brightgreen)](https://mafiaonline-production.up.railway.app)
![.NET](https://img.shields.io/badge/.NET_8-512BD4?logo=dotnet&logoColor=white)
![SignalR](https://img.shields.io/badge/SignalR-realtime-512BD4)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-4169E1?logo=postgresql&logoColor=white)
![Redis](https://img.shields.io/badge/Redis-DC382D?logo=redis&logoColor=white)
![React](https://img.shields.io/badge/React_18-61DAFB?logo=react&logoColor=black)
![TypeScript](https://img.shields.io/badge/TypeScript-3178C6?logo=typescript&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-2496ED?logo=docker&logoColor=white)

# MafiaOnline

**Browser-playable Mafia game — no install, no accounts needed to join.**

Players enter a 6-letter code, get assigned secret roles, and alternate between night phases (silent abilities) and day phases (public vote) until one faction wins.


---

## Screenshots

![Landing page](docs/screenshots/ladning.PNG)

![Lobby](docs/screenshots/lobby.PNG)

![Night phase](docs/screenshots/night-phase.PNG)

![Day phase](docs/screenshots/day-phase.PNG)

---

## Tech stack

| Layer | Details |
|---|---|
| **Backend** | ASP.NET Core 8, SignalR, EF Core + PostgreSQL |
| **Redis** | Night timers (sorted set), session token cache |
| **Auth** | Discord OAuth2 + Google OAuth2, custom session tokens |
| **Frontend** | React 18 + TypeScript, built with Vite, served as static files |
| **i18n** | English + Polish (i18next) |
| **Logging** | Serilog — console + rolling file |
| **Ops** | Health checks, per-IP rate limiting |
| **Tests** | xUnit |
| **CI / Deploy** | GitHub Actions (build + test), Docker, Railway |

---

## Architecture

The project is split into two assemblies:

```
MafiaOnline.Engine/          ← pure C# domain library, zero ASP.NET deps
├── Core/                    ← Game aggregate + commands (Start, ResolveNight, ResolveDay…)
├── Roles/                   ← 19 role implementations
├── Night/                   ← NightResolver, NightContext, ability base classes
└── Day/                     ← DayResult, DaySession

Api/                         ← ASP.NET Core host
├── Controllers/             ← REST (Auth, Lobby, Night, Day, Me)
├── Hubs/                    ← SignalR LobbyHub
├── Services/                ← LobbyService, NightService, DayService, StatisticsService,
│                              NightTimerStore + NightTimerService (Redis timers)
├── Repositories/            ← PostgresLobbyRepository (lobby state as serialised JSON)
├── Middleware/              ← SessionMiddleware (token → ICurrentUser)
├── Health/                  ← /health checks (Postgres, Redis)
├── RateLimiting/            ← per-IP rate limit policy
└── mafiaonline.frontend/    ← React SPA
```

The engine has no HTTP dependencies and can be unit-tested in isolation. `NightResolver` processes all submitted actions in priority order and handles cross-role interactions — Guardian blocks a Werewolf kill, Deceiver flips a Detective clue, Poacher trap fires before the attack lands.

---

## Redis, health checks and rate limiting

**Night timers.** Each night has a deadline stored in a Redis sorted set (`mafia:night-timers`, score = deadline in unix ms). A background service polls it every second and resolves the nights that are due. Claiming a timer is a `ZREM`, which only succeeds for one caller, so several instances can poll without resolving the same night twice. The deadline lives in Redis rather than in process memory, so a night still ends on time after a restart or deploy, and when every player acts early the timer is simply deleted. The Redis container in `docker-compose.yml` runs with AOF persistence for the same reason.

**Session cache.** Every request carries a session token, and validating it used to be a Postgres query each time. The token hash → user id mapping is now cached in Redis (sliding 30 min expiry, never longer than the session itself). If Redis is unreachable the lookup falls back to Postgres, so logins keep working.

**Health checks.** `GET /health` returns JSON with the status of Postgres and Redis. Postgres down is `Unhealthy`; Redis down is only `Degraded`. `GET /health/live` checks nothing but the process and is meant for liveness probes.

**Rate limiting.** Fixed-window limits per client IP, returning `429` with a `Retry-After` header:

| Route | Per minute |
|---|---|
| Discord / Google login (`/api/auth/*`) | 10 |
| Guest session creation (`/api/auth/session`) | 30 |
| Create lobby (`POST /api/lobbies`) | 5 |
| Join lobby (`POST /api/lobbies/join`) | 30 |
| Everything else | 300 |

`/health` is exempt. The limits are loose enough for a group of friends on one network to play together.

---

## Game flow

```
Lobby → Night phase → Day phase → Night → Day → … → Game over
         (abilities)   (voting)
```

Night is simultaneous: every player with an interactive ability submits their action within the turn timer. Once all actions are collected (or the timer expires), `NightResolver` runs, kills and clues are computed, and results broadcast over SignalR. Day follows with open voting — plurality candidate is eliminated, win conditions checked.

**Roles by team**

| Villagers | Werewolves | Neutral |
|---|---|---|
| Villager, Guardian, Detective, DogTamer, Poacher, Trailer, Seer, Peeper, Spy, Ranger, Alchemist, Sorcerer, Innkeeper | Werewolf, Dracula, Deceiver, Ghost, Charmer | Fool |

---

## Running locally

**Docker Compose (recommended)**

```bash
cp .env.example .env      # add your Discord + Google OAuth credentials
docker compose up
```

App at `http://localhost:8080`. Postgres and Redis start automatically, and migrations run on startup. Leave `REDIS_CONNECTION_STRING` empty to use the bundled Redis container.

**Without Docker**

You need the .NET 8 SDK, Node 20, a PostgreSQL database and a Redis instance (`docker run -p 6379:6379 redis:7-alpine` is enough).

```bash
cd src/MafiaOnline/Api

dotnet user-secrets set "ConnectionStrings:MafiaDb" "Host=localhost;Port=5432;Database=mafia_online;Username=postgres;Password=password"
dotnet user-secrets set "Redis:ConnectionString" "localhost:6379"
dotnet user-secrets set "Discord:ClientId" "..."
dotnet user-secrets set "Discord:ClientSecret" "..."
dotnet user-secrets set "Google:ClientId" "..."
dotnet user-secrets set "Google:ClientSecret" "..."

dotnet run      # builds the React frontend as part of the build
```

`Redis:ConnectionString` is required; the app won't start without it.

**Configuration keys**

| Setting | Environment variable |
|---|---|
| `ConnectionStrings:MafiaDb` | `ConnectionStrings__MafiaDb` |
| `Redis:ConnectionString` | `Redis__ConnectionString` |
| `Discord:ClientId` / `Discord:ClientSecret` | `Discord__ClientId` / `Discord__ClientSecret` |
| `Google:ClientId` / `Google:ClientSecret` | `Google__ClientId` / `Google__ClientSecret` |

**OAuth callback URLs**

Register these with your Discord application and Google OAuth client (Docker Compose serves on port 8080, `dotnet run` on 5138):

| Provider | Callback |
|---|---|
| Discord | `http://localhost:8080/api/auth/discord/callback` |
| Google | `http://localhost:8080/api/auth/google/callback` |

---

## Tests

```bash
dotnet test src/MafiaOnline/MafiaOnline.sln
```

**Unit tests** cover the night resolver (kills, protection, traps, clue reversal), individual role abilities, and lobby JSON serialisation round-trips.

**Integration tests** boot the real API against throwaway Postgres and Redis containers ([Testcontainers](https://dotnet.testcontainers.org/)) and drive it over HTTP. They cover:

- a night being resolved by the Redis timer when nobody acts, and the timer being cancelled when everyone acts early
- a night whose timer expired while the app was down being resolved after a restart
- sessions still working from Postgres when Redis goes down, and `/health` reporting `Degraded`
- session caching, health endpoints and rate limiting (429 + `Retry-After`)

They need Docker running and take about a minute. To run only the fast unit tests:

```bash
dotnet test src/MafiaOnline/MafiaOnline.sln --filter "Category!=Integration"
```
