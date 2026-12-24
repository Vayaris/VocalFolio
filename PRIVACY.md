# Confidentialité

- Le traitement par défaut est local. En mode API OpenAI, chaque piste audio est envoyée à OpenAI après confirmation de la réunion. La clé API reste en mémoire pour la session. Le résumé local utilise Qwen. Une connexion facultative à ChatGPT ouvre le navigateur. Après confirmation, OpenAI reçoit la consigne et le texte affichés, y compris les noms des voix. Les jetons sont protégés par Windows dans chatgpt.bin. Déconnecter efface cette copie locale. Les résumés, versions précédentes et chemins de la file sont conservés sur le PC.
- Les téléchargements de modèles contactent Hugging Face et ses hébergeurs ; les dépendances manquantes contactent GitHub/NVIDIA. Ces hébergeurs reçoivent les informations réseau normales des requêtes, notamment l’adresse IP. Aucune piste de réunion n’est jointe à ces requêtes.
- Le moteur embarqué utilise des processus enfants locaux, sans serveur HTTP de transcription.
- Les données sont dans le profil Windows, sous `%LOCALAPPDATA%\ReunionLocale`, ou le dossier personnalisé choisi. Les WAV, JSON, exports et journaux peuvent contenir des informations sensibles.
- Les fichiers ne sont pas chiffrés par l’application. Utilisez les protections Windows et une politique d’accès, de sauvegarde et de conservation adaptée.
- Un dossier synchronisé (OneDrive, sauvegarde réseau, etc.) peut être transmis par ce service indépendamment de VocalFolio.
- L’utilisateur contrôle conservation et suppression dans l’historique. La suppression n’efface pas les exports, copies, sauvegardes ou fichiers déjà synchronisés et n’est pas un effacement sécurisé.
- L’application ne recueille pas le consentement des autres participants à votre place. Voir [LEGAL.md](LEGAL.md).
