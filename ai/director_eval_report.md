# AI director evaluation

## Label mode: native

21422 labelled rows, 7 sessions, leave-one-session-out.

| policy                            |   agreement_% |   agree_mean_over_sessions_% |   agree_sd_% |   macro_F1 |   switches_per_min |   avg_shot_s | sees_subject_flag_%   |
|:----------------------------------|--------------:|-----------------------------:|-------------:|-----------:|-------------------:|-------------:|:----------------------|
| human operator (reference)        |        100    |                       100    |         0    |       1    |               2.6  |        21.88 | -                     |
| random                            |          7.67 |                         7    |         1.46 |       0.07 |              28.73 |         2.08 | 99.83                 |
| majority                          |          4.19 |                         2.37 |         2.31 |       0.01 |               0    |       421.89 | 100.00                |
| fixed default (PLAYER_STABILIZED) |         14.08 |                         7.31 |         7.99 |       0.02 |               0    |       421.89 | 100.00                |
| rule policy                       |         33.23 |                        30.98 |        16.69 |       0.17 |               2.36 |        24.01 | 100.00                |
| event lookup                      |          9.44 |                         8.84 |        10.25 |       0.07 |               1.93 |        28.95 | 99.49                 |
| model (no hold)                   |         31.08 |                        21.7  |        14.88 |       0.21 |               4.33 |        13.42 | 100.00                |
| model                             |         30.72 |                        21.55 |        14.77 |       0.21 |               4.16 |        13.93 | 99.97                 |
| model + stable                    |         29.31 |                        20.95 |        14.19 |       0.2  |               3.23 |        17.79 | 99.97                 |
| model deployed (server code)      |         21.5  |                        14.97 |        13.26 |       0.2  |               2.52 |        22.54 | 99.99                 |

## Label mode: five

21422 labelled rows, 7 sessions, leave-one-session-out.

| policy                            |   agreement_% |   agree_mean_over_sessions_% |   agree_sd_% |   macro_F1 |   switches_per_min |   avg_shot_s | sees_subject_flag_%   |
|:----------------------------------|--------------:|-----------------------------:|-------------:|-----------:|-------------------:|-------------:|:----------------------|
| human operator (reference)        |        100    |                       100    |         0    |       1    |               2.13 |        26.37 | -                     |
| random                            |         19.4  |                        19.31 |         1.77 |       0.18 |              28.42 |         2.1  | 100.00                |
| majority                          |         37.78 |                        33.96 |        31.14 |       0.11 |               0    |       421.89 | 100.00                |
| fixed default (PLAYER_STABILIZED) |         23.37 |                        24.98 |        18.32 |       0.08 |               0    |       421.89 | 100.00                |
| rule policy                       |         45.7  |                        36.09 |        23.74 |       0.48 |               1.69 |        32.81 | 100.00                |
| event lookup                      |         58.4  |                        54.63 |        26.98 |       0.41 |               1.75 |        31.76 | 100.00                |
| model (no hold)                   |         63.4  |                        38.94 |        32.16 |       0.56 |               1.73 |        32.1  | 100.00                |
| model                             |         63.41 |                        38.97 |        32.17 |       0.56 |               1.73 |        32.1  | 100.00                |
| model + stable                    |         63.41 |                        38.97 |        32.17 |       0.56 |               1.73 |        32.1  | 100.00                |
| model deployed (server code)      |         58.74 |                        35.4  |        29.61 |       0.59 |               1.93 |        28.95 | 100.00                |
