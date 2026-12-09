# Test docka i paska – po każdym wydaniu

Krótki scenariusz ręczny dla paska na całą szerokość i docka. Każdy punkt: zrób, sprawdź „oczekiwane”. Gdy coś nie zadziała –
**prawy przycisk na pasku → „Diagnostyka docka…”** i wklej raport ze schowka do zgłoszenia (raport podaje tylko nazwy plików
programów i klasy okien, nigdy tytułów okien).

Przygotowanie: pasek włączony (Ustawienia → Ogólne → Pasek na całą szerokość), dock włączony, co najmniej: jeden przypięty program
z jednym oknem (np. Notatnik), jeden z kilkoma oknami (np. Eksplorator z 2–3 oknami), jeden stos z 2–3 programami.

## 1. Przełączanie jednego okna
1. Notatnik w tle (kliknij pulpit) → klik w ikonę Notatnika. **Oczekiwane:** okno na wierzchu, pod ikoną dłuższa kreska.
2. Klik ponownie. **Oczekiwane:** okno się minimalizuje.
3. Klik trzeci raz. **Oczekiwane:** okno wraca.
4. Klik w ikonę „w biegu” – kursor jeszcze się przesuwa po docku w chwili kliknięcia. **Oczekiwane:** to jest klik (okno reaguje), nie przeciąganie.
5. Okno Notatnika z otwartym „Zapisać zmiany?” na wierzchu → klik w ikonę. **Oczekiwane:** program idzie w dół (dialog należy do niego).
6. Klik na tablicy TaskWall, potem w ikonę programu, który był ostatnio na wierzchu. **Oczekiwane:** program wychodzi na wierzch (nie minimalizuje się).

## 2. Kilka okien
1. Klik w ikonę programu z kilkoma oknami, gdy żadne nie jest na wierzchu. **Oczekiwane:** podglądy okien nad (pod) paskiem.
2. Klik w kafelek podglądu. **Oczekiwane:** to okno na wierzchu, podglądy znikają.
3. „Wszystkie okna”. **Oczekiwane:** wszystkie okna programu wracają, na wierzchu to używane ostatnio.
4. Jedno z okien na wierzchu → klik w ikonę. **Oczekiwane:** wszystkie okna programu się minimalizują.
5. Najechanie i przytrzymanie kursora ~0,7 s. **Oczekiwane:** podglądy; zjazd kursorem – znikają po chwili.

## 3. Okno zminimalizowane, zmaksymalizowane
1. Zmaksymalizuj okno, zminimalizuj je, klik w ikonę. **Oczekiwane:** wraca zmaksymalizowane (nie w małym rozmiarze).
2. Okno zmaksymalizowane, „cienki dock” włączony. **Oczekiwane:** ikony cienkie; najechanie na pasek – rosną.

## 4. Program uruchomiony jako administrator
1. Uruchom np. Menedżera zadań albo wiersz poleceń jako administrator, zminimalizuj, klik w ikonę.
   **Oczekiwane:** okno wraca i jest na wierzchu (TaskWall nie jest administratorem).
2. Klik ponownie. **Oczekiwane:** minimalizuje się (albo – jeśli Windows na to nie pozwala – raport pokazuje „elevated”).
3. Ctrl+Shift+klik w przypiętą ikonę. **Oczekiwane:** monit UAC; anulowanie nie jest błędem.

## 5. Inny pulpit wirtualny
1. Otwórz program na pulpicie 2, wróć na pulpit 1. **Oczekiwane:** jego okno nie ma kropki w docku na pulpicie 1.
2. Klik w jego ikonę na pulpicie 1. **Oczekiwane:** jak pasek zadań Windows („tylko ten pulpit”) – program dostaje nowe okno tutaj;
   program jednoinstancyjny może sam przełączyć na pulpit 2 – wtedy jego okno jest na wierzchu.
3. Przełączanie pulpitów (Ctrl+Win+strzałka) tam i z powrotem, potem klik w program z oknem na bieżącym pulpicie. **Oczekiwane:** okno na wierzchu za pierwszym razem.

## 6. Stosy
1. Klik w stos. **Oczekiwane:** wyspa się otwiera. Klik ponownie – zamyka się.
2. Otwarta wyspa jednego stosu → klik w drugi stos. **Oczekiwane:** wyspa przechodzi na drugi stos.
3. Najechanie na stos (z „otwieraj stosy po najechaniu”). **Oczekiwane:** wyspa otwiera się bez zabierania fokusu oknu na wierzchu; zjazd kursorem – zamyka się.
4. Klik w program w wyspie: uruchomiony – jego okno na wierzchu; nieuruchomiony – startuje, ikona stosu podskakuje.
5. Przeciągnięcie ikony programu na stos. **Oczekiwane:** program trafia do stosu.

## 7. Win+1…9
1. Win+1 … Win+9 (Win+0 = 10.). **Oczekiwane:** jak klik w n-tą ikonę (bez lupy); menu Start się nie otwiera.
2. Shift+Win+n. **Oczekiwane:** nowe okno programu.
3. Win+n dla programu na wierzchu. **Oczekiwane:** minimalizuje się.

## 8. Upuszczanie plików
1. Przeciągnij plik z Eksploratora na ikonę programu (np. .txt na Notatnik). **Oczekiwane:** ikona podświetlona, plik otwiera się w tym programie.
2. Na lupę i na stos. **Oczekiwane:** nie przyjmują pliku.

## 9. Kilka monitorów
1. „Pasek na każdym monitorze”: każdy dock pokazuje okna swojego monitora.
2. Przeciągnij okno na drugi monitor (albo Win+Shift+strzałka). **Oczekiwane:** ikona przechodzi do docka drugiego monitora.
3. Win+n na monitorze, gdzie jest okno na wierzchu. **Oczekiwane:** działa dock tego monitora.
4. Monitory z różnym skalowaniem (100% / 150%): podglądy i wyspy stoją przy pasku, nie obok.

## 10. Gra / film na pełnym ekranie
1. Film na pełnym ekranie (F11 w przeglądarce, YouTube „pełny ekran”). **Oczekiwane:** pasek się chowa.
2. Wyjście z pełnego ekranu. **Oczekiwane:** pasek wraca (najpóźniej po ~4 s, nawet gdy Windows „zapomni” o tym powiedzieć).
3. Gra pełnoekranowa: Alt+Tab do innego okna i z powrotem; zamknięcie gry. **Oczekiwane:** pasek nie wychodzi nad grę, po zamknięciu wraca.

## 11. Restart Eksploratora
1. Menedżer zadań → Eksplorator Windows → Uruchom ponownie. **Oczekiwane:** pasek nadal zajmuje swój pas (okna zmaksymalizowane go nie zasłaniają), pasek zadań Windows pozostaje ukryty, dock dalej reaguje na nowe okna i kliknięcia. W raporcie diagnostyki: „Explorer restarted”.

## 12. Na koniec
1. Prawy przycisk na pasku → „Diagnostyka docka…”. **Oczekiwane:** krótki dymek „Skopiowano raport…”, w schowku raport: wersja, ustawienia,
   ostatnie działania z „OK”; żadnych tytułów okien.
2. Zakończ TaskWall z Menedżera zadań (proces). **Oczekiwane:** pas ekranu zwolniony, pasek zadań Windows wraca (strażnik).
