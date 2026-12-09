# OpticalVolume

Rend le volume Windows utilisable sur les sorties audio USB vers optique (S/PDIF)
dont le volume matériel n'agit pas sur la sortie numérique.

Certains adaptateurs annoncent à Windows un réglage de volume matériel. Windows
s'en sert au lieu d'atténuer le son lui-même, mais sur ces adaptateurs ce réglage
ne touche que la sortie analogique : la sortie optique reste à plein niveau, quel
que soit le curseur.

OpticalVolume installe un petit module dans le moteur audio de Windows, sur la
sortie choisie, qui applique le volume du curseur au signal numérique.

## État

En cours de conception. `prototype/` contient la première version, qui passait
par Equalizer APO et un programme en arrière-plan.
