# AI Travel Inspector

![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)
![Tesseract OCR](https://img.shields.io/badge/OCR-Tesseract-5A5A5A)
![Groq](https://img.shields.io/badge/AI-Groq-F55036)
![Docker](https://img.shields.io/badge/Docker-2496ED)
![HTML5](https://img.shields.io/badge/HTML5-E34F26)
![CSS3](https://img.shields.io/badge/CSS3-1572B6)
![JavaScript](https://img.shields.io/badge/JavaScript-F7DF1E)
![License](https://img.shields.io/badge/License-MIT-green)

## Beskrivning

AI Travel Inspector hjälper dig att samla resebokningar på ett ställe. Ladda upp
flyg, hotell och aktivitetsdokument så läser appen av innehållet och en
AI-modell skapar en strukturerad resplan. Du kan sedan ställa frågor om resan i en
inbyggd chatt. Har du inte bokat än kan du planera resan med AI:n först och lägga till
dokumenten senare.

Appens språk är engelska. Den har ingen databas: konton och resor sparas som JSON-filer
på servern.

---

## Arkitektur

- ASP.NET Core Minimal APIs på .NET 10
- Poppler och Tesseract, eller Azure AI Document Intelligence
- OpenAI-kompatibelt Chat Completions API, till exempel Groq
- Docker
- HTML, CSS och vanlig JavaScript

### Så fungerar det

1. `LocalDocumentAnalysisService` läser texten med Poppler, och med Tesseract när
   filen är en bild eller en skannad PDF. Om `DOCUMENT_ENDPOINT` är ifylld
   används i stället `DocumentAnalysisService` med Azure.
2. `GenerativeAiService` skickar dokumenttexten till AI-tjänsten via Chat
   Completions API och använder Structured Outputs för att få ett svar i resplanens JSON-
   format.
3. Backend-koden mappar svaret till modellerna `TravelPlan`, `TripSegment`,
   `TravelDocument` och `ChatTurn`.
4. `JsonTravelRepository` sparar resorna lokalt i
   `AI_Travel_Inspector\Data\trips`, med en fil per användare.
5. `LiveOffers` söker flyg hos Kiwi.com, hotell via trivago och aktiviteter hos Peek, genom
   de tjänster (MCP) som företagen har för AI-assistenter. Ingen nyckel behövs. AI-modellen
   läser träffarna och skriver sitt svar utifrån dem. `BookingLinks` gör länkarna till vanliga
   sökningar.
6. Den statiska frontendkoden i `wwwroot` visar resan och kommunicerar med
   backendens API.

Structured Outputs hjälper modellen att följa rätt format, men garanterar inte
att uppgifterna är korrekta. Långa dokumenttexter kan dessutom kortas innan de
skickas till modellen.

---

## Funktioner

- Läser PDF-, PNG-, JPG-, JPEG-, TIFF- och BMP-filer med OCR.
- Skapar en resplan med resenärer, datum, sammanfattning och bokningsdelar.
- Visar resan som en kronologisk tidslinje.
- Sparar, öppnar, redigerar och tar bort resor.
- Låter dig planera en resa och få förslag i chatten innan du har några dokument.
- Söker riktiga flyg, hotell och aktiviteter från chatten, med priser och länkar för att boka.
  För tåg, bussar, hyrbilar och restauranger visas en länk till en färdig sökning.
- Läser andra priser på webbsidor, till exempel taxi och museibiljetter, och visar källorna.
  När priserna varierar skrivs lägsta och högsta pris.
- Ger förslag som passar det du har frågat om i dina andra resor.
- Svarar på det språk du skriver på, med rubriker, listor och färger.
- Visar chatten i helskärm när du skriver. Gå tillbaka med pilen, **Esc** eller telefonens
  bakåtknapp. På dator skickar **Enter** och **Skift+Enter** gör en ny rad.
- Låter dig chatta om resan och rensa chatthistoriken.
- Har konton där man loggar in med e-post eller användarnamn. Bara användarnamnet visas
  i appen, och varje användare ser bara sina egna resor.
- Kan installeras som app på mobil och dator.
- Fungerar på mobil och har ljust och mörkt tema. Temat följer systemet tills du
  väljer själv med knappen.

Varje uppladdad fil får vara högst **20 MB**. Filer där OCR inte hittar läsbar
text kan inte användas.

### Använd appen

Har du inte bokat än skriver du i chatten under **Plan A New Trip**. Första frågan sparas
som en resa under **Saved Trips**. Öppna den när du har bokat och följ stegen nedan, så
läggs filerna till i samma resa och chatten finns kvar. **New Trip** börjar en ny resa.

Skriv varifrån du reser, datum och hur många ni är, så visar chatten flyg och hotell med
priser. Själva bokningen och betalningen gör du hos Kiwi.com, trivago eller Peek. Kontrollera
alltid pris, tider och villkor där.

1. Välj eller dra in en eller flera bokningsfiler.
2. Tryck **Extract Travel Information** för att läsa dokumenten.
3. Granska dokumentlistan och välj **Generate Travel Summary**.
4. Öppna den skapade resan under **Saved Trips**. Där kan du redigera resans
   dokument, ta bort resan eller fråga chatten om resan.

Modellen skapar bland annat segment av typen Flight, Hotel, Activity och
Transport. Kontrollera alltid datum, tider, resenärsnamn och bokningsreferenser
mot originaldokumenten innan du förlitar dig på resplanen.

---

## API-endpoints

Allt utom `/api/auth` kräver inloggning.

| Metod | Endpoint | Beskrivning |
| --- | --- | --- |
| `GET` | `/api/auth/me` | Visa inloggad användare |
| `POST` | `/api/auth/register` | Skapa konto |
| `POST` | `/api/auth/login` | Logga in med e-post eller användarnamn |
| `POST` | `/api/auth/email` | Lägg till eller byt e-post, kräver inloggning och lösenord |
| `POST` | `/api/auth/logout` | Logga ut |
| `POST` | `/api/analyze` | OCR på en uppladdad fil |
| `GET` | `/api/travel` | Lista sparade resor |
| `POST` | `/api/travel` | Skapa en resa från extraherade dokument |
| `GET` | `/api/travel/{id}` | Hämta en resa |
| `PUT` | `/api/travel/{id}` | Bygg om en resa från dokumenten |
| `POST` | `/api/travel/chat` | Ställ första frågan om en ny resa utan dokument |
| `POST` | `/api/travel/{id}/chat` | Skicka ett chattmeddelande |
| `DELETE` | `/api/travel/{id}` | Ta bort en resa |
| `DELETE` | `/api/travel/{id}/chat` | Rensa en resas chatthistorik |

### App Admin: admin/v1

Finns bara när `ADMIN_API_KEY` är satt, och bara på port **8090**. Varje anrop måste ha
headern `Authorization: Bearer <ADMIN_API_KEY>`. Se
[Styra appen från App Admin](#styra-appen-från-app-admin).

| Metod | Endpoint | Beskrivning |
| --- | --- | --- |
| `GET` | `/admin/v1/status` | Visa inställningar och användning |
| `PATCH` | `/admin/v1/settings` | Ändra gränser, AI-paus och nya konton |
| `GET` | `/admin/v1/invites` | Lista inbjudningskoder |
| `POST` | `/admin/v1/invites` | Skapa en inbjudningskod |
| `DELETE` | `/admin/v1/invites/{id}` | Ta bort en inbjudningskod |
| `GET` | `/admin/v1/accounts` | Lista konton |
| `DELETE` | `/admin/v1/accounts/{id}` | Ta bort ett konto |

---

## Projektstruktur

```text
AI-Travel-Inspector/
├─ Dockerfile
├─ .dockerignore
├─ LICENSE
├─ README.md
├─ AI_Travel_Inspector/
│  ├─ AI Travel Inspector.csproj
│  ├─ Program.cs                 API-endpoints och appstart
│  ├─ appsettings.json
│  ├─ appsettings.Development.json
│  ├─ .env.example               mall för lokal konfiguration
│  ├─ Admin/                     admin-delen för App Admin
│  ├─ Models/                    resemodeller, konton och inställningar
│  ├─ Properties/
│  ├─ Repositories/              JSON-baserad lagring
│  ├─ Services/                  OCR, AI, inloggning och gränser
│  ├─ wwwroot/                   HTML, CSS, JavaScript och ikoner
│  └─ Data/                      sparade konton och resor, skapas av appen
└─ AI_Travel_Inspector.Tests/    tester för konton, chatten, gränserna och admin-delen
```

---

## Lokal utveckling

### Förutsättningar

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- En API-nyckel till en AI-tjänst med OpenAI-kompatibelt API, till exempel
  [Groq](https://console.groq.com/keys) som har en gratisnivå
- För att läsa dokument, ett av följande:
  - Docker (Poppler och Tesseract ingår i imagen)
  - Poppler och Tesseract installerade lokalt
  - En Azure AI Document Intelligence-resurs

### Kom igång

Öppna PowerShell i projektets rotmapp och gå till appmappen:

```powershell
cd AI_Travel_Inspector
Copy-Item .env.example .env
```

Öppna `AI_Travel_Inspector\.env` och fyll i din nyckel:

```dotenv
OPENAI_ENDPOINT=https://api.groq.com/openai/v1
OPENAI_KEY=<din-nyckel>
OPENAI_DEPLOYMENT=openai/gpt-oss-120b
OPENAI_MAX_INPUT_CHARS=12000
```

Alla inställningar förklaras under [Konfiguration](#konfiguration).

Starta appen från `AI_Travel_Inspector`:

```powershell
dotnet run
```

Öppna sedan **http://localhost:5136** i webbläsaren.

> `.env` är git-ignorerad. Lägg aldrig riktiga nycklar i källkod eller i Git.

### Bygg och testa

Bygg projektet från appmappen:

```powershell
dotnet build
```

Kör testerna från projektets rotmapp. De använder en låtsas-AI och en egen
tillfällig datamapp:

```powershell
cd AI_Travel_Inspector.Tests
dotnet test
```

---

## Deployment

### Docker

```powershell
docker build -t ai-travel-inspector .
docker run --rm -p 8080:8080 --env-file AI_Travel_Inspector/.env -v travel-data:/app/Data ai-travel-inspector
```

Appen lyssnar på port **8080**.

- `REGISTRATION_CODE` läggs till i `.env` om det ska krävas en inbjudningskod för
  att skapa konto.
- Volymen `/app/Data` behövs, annars försvinner konton och resor när containern
  byts ut.
- Öppna appen via **https**. Inloggningen fungerar inte över vanlig http, förutom
  på `localhost`.

### Styra appen från App Admin

Med `ADMIN_API_KEY` (minst 32 tecken) startar en admin-del på port **8090**. Där kan
App Admin läsa status, ändra gränser, pausa AI, öppna eller stänga för nya konton
och skapa inbjudningskoder som fungerar en gång i 7 dagar. Där går det också att se och
ta bort konton.

- Porten ska bara nås inom serverns interna nätverk. Lägg den aldrig under **Ports
  Exposes** eller **Port Mappings** i Coolify.
- Tills en inställning ändras från App Admin gäller miljövariablerna. Därefter
  gäller de sparade värdena i `Data\app-settings.json`, även efter en omstart.
- `REGISTRATION_CODE` fungerar bredvid engångskoderna så länge kod krävs.
- Kontolistan visar e-post (användarnamn för äldre konton utan e-post), när kontot skapades och hur mycket det sparar.
  Lösenord, resor, dokument och chattar visas aldrig.
- Ett borttaget konto försvinner med sina resor och sin AI-räknare, och personen
  loggas ut direkt på alla enheter. Det går inte att ångra i appen.

---

## Konfiguration

Inställningarna läses från miljövariabler, lokalt från `AI_Travel_Inspector\.env`.

`OPENAI_MAX_INPUT_CHARS` är valfri och begränsar hur mycket dokumenttext som
skickas per anrop, eftersom gratisnivåer har låga gränser. Vill du använda Azure
AI Document Intelligence fyller du även i `DOCUMENT_ENDPOINT` och `DOCUMENT_KEY`.

`LIVE_TRAVEL_SEARCH=off` stänger av sökningen hos Kiwi.com, trivago och Peek. Då visas bara
länkar till sökningar. Är den tom är sökningen på.

`WEB_SEARCH_MODEL` är modellen som läser priser på webbsidor. Är den tom används
`openai/gpt-oss-20b` hos Groq, och ingen modell hos andra AI-tjänster. `off` stänger av det.

Fyra valfria inställningar begränsar användningen. Är de tomma gäller värdena här:

| Inställning | Standard | Gräns |
| --- | --- | --- |
| `AI_DAILY_LIMIT_PER_USER` | 10 | AI-anrop per användare och dygn |
| `AI_DAILY_LIMIT_TOTAL` | 45 | AI-anrop per dygn för hela appen |
| `STORAGE_LIMIT_MB_PER_USER` | 50 | Sparad data per användare i MB |
| `STORAGE_LIMIT_MB_TOTAL` | 5120 | Sparade resor för alla användare i MB (5 GB) |

Två inställningar till är valfria: `REGISTRATION_CODE` och `ADMIN_API_KEY`. De beskrivs
under [Deployment](#deployment).

---

## Säkerhet

- Dokument läses på den egna servern, om inte Azure har konfigurerats.
- Den extraherade texten skickas till AI-tjänsten för att skapa resplanen och
  besvara chattfrågor.
- Kiwi.com, trivago och Peek får bara orter, datum, antal vuxna, valuta, land och ett sökord.
  De får inget om kontot, chatten eller dokumenten.
- När priser söks på webben skickar AI-tjänsten bara en kort sökfråga, till exempel om taxi i Rom.
- AI-tjänsten får också korta utdrag ur användarens egna tidigare frågor och resor, så att
  förslagen passar. Andra användares resor skickas aldrig med. Tar man bort en resa används den
  inte längre.
- Resor, dokumenttext och chatthistorik sparas lokalt i `Data\trips`,
  med en fil per användare. En äldre `travel.json` delas upp automatiskt och
  sparas som `travel-old-<tid>.json`.
- Chatthistoriken är begränsad till de senaste 40 meddelandena per resa.
- E-post och användarnamn sparas i `Data\users.json`. E-postadressen kontrolleras inte
  med något mejl. Konton från tiden före e-post loggar in med användarnamnet och kan
  lägga till en adress i appen.
- Lösenord sparas bara som hash i `Data\users.json`. Inloggningen ligger i en
  HttpOnly-cookie som gäller i 14 dagar.
- Inloggning och registrering är begränsade till 20 försök per 15 minuter och
  IP-adress.
- `REGISTRATION_CODE` är en inbjudningskod som krävs för att skapa konto. Är den
  tom kan vem som helst registrera sig.
- Engångskoder sparas bara som hash i `Data\invites.json`.
- Är `Data\app-settings.json` skadad stängs nya konton tills inställningarna sparas
  igen. Resten av appen fungerar.
- Varje anrop till AI-tjänsten räknas i `Data\ai-usage.json`: när en resa skapas
  eller byggs om och för varje chattfråga. En fråga som hittar flyg, hotell eller aktiviteter
  räknas som två. Räkningen börjar om 00:00 UTC. När gränsen är nådd fungerar resten av appen
  som vanligt.
- Sökningen efter priser på webben räknas inte där, för den har en egen gräns hos Groq. Gratis
  räcker den till ungefär tio sökningar per dygn för hela appen. Sedan säger chatten att priset
  inte kunde läsas.
- Sparade resor, med dokumenttext och chatt, får som standard ta högst 50 MB per användare
  och 5 GB för alla tillsammans.
- Glömda lösenord kan inte återställas i appen.

---

## English Summary

AI Travel Inspector collects travel bookings in one place. You upload flight, hotel and
activity documents, the app reads them with OCR, and an AI model turns them into a
structured trip plan with a timeline. You can then ask questions about the trip in a
built-in chat. You can also plan a trip with the AI before you have booked anything, and add
the documents later. The chat finds real flights, hotels and activities with prices and
booking links, and answers in the language you write in. The user interface is in English.

Every user has an account, logs in with an email address or username, and only sees their
own trips. The app limits the number of AI
requests per day and the amount of stored data. Always check dates, times, names and
booking references against the original documents, because the AI model can be wrong.

The backend is built with ASP.NET Core Minimal APIs on .NET 10, and the frontend with
HTML, CSS and plain JavaScript. Documents are read on the server with Poppler and
Tesseract, or with Azure AI Document Intelligence. The extracted text is sent to an AI
service with an OpenAI-compatible API, such as Groq. Accounts and trips are stored as JSON
files, and the app runs in Docker.

## Utvecklare

**Alaa Alsous**
