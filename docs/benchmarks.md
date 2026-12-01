# Benchmark storico della pipeline

Confronto storico fra baseline B10 e fase 6. Windows 11 x64, 8 core e 16 processori logici, circa 31 GiB di RAM visibile, SDK 10.0.404 e Desktop Runtime 10.0.15, configurazione Release. Nessuna finestra visibile, debugger o client UI Automation. I risultati si riferiscono alle build misurate allora.

Collector Windows, campioni System, PortMonitor e MainViewModel su dispatcher WPF. Registri in memoria, contesto Node disabilitato, nessuna sessione utente. Ogni run ha 15 s di warmup e 60 s di misura, con altri 2 s di assestamento in pausa. Campionamento ogni 5 s più l'ultimo punto. La CPU del processo in percentuale macchina è normalizzata su 16 processori logici. Il carico host differisce fra i due run. Le durate di proiezione Ports riguardano gli eventi della vista, non la latenza dell'intera finestra.

| Misura | B10 attivo | Fase 6 attivo | B10 pausa | Fase 6 pausa |
| --- | ---: | ---: | ---: | ---: |
| CPU processo, % macchina | 0,501 | 0,194 | 0,020 | 0,007 |
| CPU processo, % di un core | 8,019 | 3,099 | 0,312 | 0,104 |
| CPU host, % | 34,72 | 16,88 | 30,59 | 10,59 |
| Working Set medio, MiB | 86,06 | 86,44 | 79,35 | 77,07 |
| Privata media, MiB | 40,09 | 40,55 | 34,01 | 31,49 |
| Privata min–max, MiB | 35,22–48,43 | 33,59–47,50 | 33,26–37,70 | 31,04–33,00 |
| Heap gestito medio stimato, MiB | 7,79 | 7,20 | 10,40 | 9,84 |
| Allocazioni, MiB/s | 3,201 | 3,044 | 0,0010 | 0,0012 |
| Raccolte GC gen 0/1/2 | 24/14/2 | 23/15/2 | 0/0/0 | 0/0/0 |
| Pausa GC cumulata, ms | 131 | 63 | 0 | 0 |
| Handle min–max | 380–383 | 380–383 | 374–380 | 375–380 |
| Thread min–max | 13–16 | 13–16 | 11–15 | 12–15 |
| Scansioni concluse nella finestra | 57 | 58 | 0 | 0 |
| Endpoint osservati per snapshot | 263–271 | 270–300 | — | — |
| Scansione p95, ms | 86,4 | 47,8 | — | — |
| Proiezione righe Ports p95, ms | 0,92 | 0,58 | — | — |
| Primo snapshot host diagnostico, ms | 4.143 | 611 | 898 | 469 |
