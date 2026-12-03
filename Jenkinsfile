pipeline {
    agent any

    options {
        skipDefaultCheckout()
        disableConcurrentBuilds()
    }

    triggers {
        pollSCM('H/2 * * * *')
    }

    parameters {
        booleanParam(name: 'CHECK_KUBERNETES', defaultValue: false, description: 'Run diagnostics against the configured Kubernetes cluster')
    }

    stages {
        stage('Checkout') {
            steps {
                checkout scm
            }
        }

        stage('Tool versions') {
            steps {
                sh '''
                    dotnet --version
                    git --version
                    docker --version
                    docker info
                    kubectl version --client
                '''
            }
        }

        stage('Restore') {
            steps {
                sh 'dotnet restore DistributedSystem.slnx'
            }
        }

        stage('Build') {
            steps {
                sh 'dotnet build DistributedSystem.slnx --configuration Release --no-restore'
            }
        }

        stage('Test') {
            steps {
                sh 'bash Tests/Invoke-JenkinsTests.sh "TestResults/ci-${BUILD_NUMBER}"'
            }
            post {
                always {
                    archiveArtifacts artifacts: "TestResults/ci-${env.BUILD_NUMBER}/**", allowEmptyArchive: true
                }
            }
        }

        stage('Package') {
            steps {
                sh 'docker build -f Server/Dockerfile -t "car-rental-server:${BUILD_NUMBER}" .'
            }
        }

        stage('Kubernetes diagnostics') {
            when {
                expression { params.CHECK_KUBERNETES == true }
            }
            steps {
                sh '''
                    kubectl config current-context
                    kubectl cluster-info
                    kubectl get nodes
                    kubectl get deployments
                    kubectl get pods
                    kubectl describe deployment car-rental-server
                '''
            }
        }
    }
}
