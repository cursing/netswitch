# NetSwitch

Windows εργαλείο για δύο συνδέσεις: VDSL για gaming, κινητό (hotspot ή USB tethering) για downloads.

## Εγκατάσταση
1. Κατέβασε το `NetSwitch.zip` από τα Releases.
2. Αποσυμπίεσέ το σε δικό του φάκελο.
3. Τρέξε το `NetSwitch.exe` (ζητάει δικαιώματα administrator).

## Λειτουργίες
- **Όλα από VDSL / Όλα από κινητό**: αλλάζει μόνο την προτεραιότητα των adapters. Ο driver δεν φορτώνεται.
- **Gaming + Download**: οι εφαρμογές με «Κινητό» στέλνουν το TCP από το κινητό, μέσω του WinDivert. Όλα τα άλλα μένουν στο VDSL.

## Προσοχή
Στη λειτουργία Gaming + Download φορτώνεται kernel driver. Ορισμένα anti-cheat μπορεί να τον απορρίψουν.
Δεν υπάρχει εγγύηση ότι δεν θα υπάρξει ban. Βάλε τα παιχνίδια με αυστηρό anti-cheat στη λίστα προστασίας.
